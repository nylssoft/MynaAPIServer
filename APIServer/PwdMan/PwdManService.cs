/*
    Myna API Server
    Copyright (C) 2020-2026 Niels Stockfleth

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/
using APIServer.Database;
using APIServer.Document;
using APIServer.Document.Model;
using APIServer.PasswordGenerator;
using APIServer.PwdMan.Model;
using Azure;
using Azure.Communication.Email;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Markdig;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace APIServer.PwdMan
{
    public class PwdManService(
        IConfiguration configuration,
        ILogger<PwdManService> logger,
        DbPostgresContext dbPostgresContext,
        IMemoryCache memoryCache,
        PasskeyFidoFactory passkeyFidoFactory,
        PasskeyAuthenticationStore passkeyAuthenticationStore) : IPwdManService
    {
        public IConfiguration Configuration { get; } = configuration;

        private readonly ILogger logger = logger;

        private readonly DbPostgresContext dbPostgresContext = dbPostgresContext;

        private readonly IMemoryCache memoryCache = memoryCache;

        private static readonly PasswordHasher<string> PasswordHasher = new();
        private static readonly string DummyPasswordHash = PasswordHasher.HashPassword("unknown-user", "not-a-real-password");

        private const string LegacyProfilePhotoMigrationSettingKey = "pwdman-legacy-profile-photo-migration-v1";

        // --- reset password

        public async Task RequestResetPasswordAsync(string email, string ipAddress, string locale, string captcha)
        {
            logger.LogDebug("Request password reset for email addresss '{email}' and locale '{locale}' from IP address {ipAddress}.", email, locale, ipAddress);
            var opt = GetOptions();
            await ValidateCaptchaAsync(captcha, opt.FriendlyCaptchaConfig);
            if (!IsValidEmailAddress(email))
            {
                throw new InvalidEmailAddressException();
            }
            email = email.ToLowerInvariant();
            var dbContext = GetDbContext();
            var lastRequestedUtc = dbContext.DbResetPasswords.Where((r) => r.IpAddress == ipAddress).Max<DbResetPassword, DateTime?>((r) => r.RequestedUtc);
            if (lastRequestedUtc != null)
            {
                int min = Convert.ToInt32((DateTime.UtcNow - lastRequestedUtc.Value).TotalMinutes);
                if (min < opt.ResetPasswordTokenExpireMinutes)
                {
                    logger.LogDebug("Password reset request was throttled for IP address {ipAddress}.", ipAddress);
                    return;
                }
            }
            var user = dbContext.DbUsers.SingleOrDefault((u) => u.Email == email);
            if (user == null || !user.AllowResetPassword)
            {
                logger.LogDebug("Password reset request is not applicable for email address {email}.", email);
                return;
            }
            try
            {
                CheckLoginIpAddress(dbContext, user, ipAddress, opt);
            }
            catch (AccountLockedException)
            {
                logger.LogDebug("Password reset request was suppressed for a locked account.");
                return;
            }
            var pwdgen = new PwdGen
            {
                Length = 12,
                LowerCharacters = "",
                Symbols = "",
                Digits = "123456789",
                UpperCharacters = "ABCDEFGHJKLMNPQRSTUVWXYZ",
                MinDigits = 2,
                MinUpperCharacters = 2,
                MinLowerCharacters = 0,
                MinSymbols = 0
            };
            var resetpwd = dbContext.DbResetPasswords.SingleOrDefault((r) => r.Email == email);
            if (resetpwd == null)
            {
                resetpwd = new DbResetPassword
                {
                    Email = email,
                    Token = pwdgen.Generate(),
                    RequestedUtc = DateTime.UtcNow,
                    IpAddress = ipAddress
                };
                dbContext.DbResetPasswords.Add(resetpwd);
            }
            else
            {
                resetpwd.Token = pwdgen.Generate();
                resetpwd.RequestedUtc = DateTime.UtcNow;
                resetpwd.IpAddress = ipAddress;
            }
            dbContext.SaveChanges();
            await SendResetPasswordEmailAsync(user, resetpwd.Token, email, opt, GetValidLocale(locale, dbContext, email));
        }

        public void ResetPassword(UserResetPasswordModel resetPasswordModel, string ipAddress)
        {
            logger.LogDebug("Reset password for email addresss '{email}'.", resetPasswordModel.Email);
            var email = resetPasswordModel.Email.ToLowerInvariant();
            var dbContext = GetDbContext();
            var user = dbContext.DbUsers.SingleOrDefault((u) => u.Email == email);
            if (user == null)
            {
                throw new InvalidSecurityCodeException();
            }
            var resetpwd = dbContext.DbResetPasswords.SingleOrDefault((r) => r.Email == email);
            if (resetpwd == null || !user.AllowResetPassword)
            {
                throw new InvalidSecurityCodeException();
            }
            var opt = GetOptions();
            DbLoginIpAddress loginIpAddress;
            try
            {
                loginIpAddress = CheckLoginIpAddress(dbContext, user, ipAddress, opt);
            }
            catch (AccountLockedException)
            {
                throw new InvalidSecurityCodeException();
            }
            if (resetpwd.Token != resetPasswordModel.Token)
            {
                loginIpAddress.Failed += 1;
                dbContext.SaveChanges();
                throw new InvalidSecurityCodeException();
            }
            var diff = (DateTime.UtcNow - resetpwd.RequestedUtc).TotalMinutes;
            if (diff > opt.ResetPasswordTokenExpireMinutes)
            {
                throw new ExpiredSecurityCodeException();
            }
            if (!VerifyPasswordStrength(resetPasswordModel.Password))
            {
                throw new PasswordNotStrongEnoughException();
            }
            var hasher = new PasswordHasher<string>();
            var hash = hasher.HashPassword(user.Name, resetPasswordModel.Password);
            user.PasswordHash = hash;
            user.SessionVersion = checked(user.SessionVersion + 1);
            loginIpAddress.Failed = 0;
            dbContext.DbResetPasswords.Remove(resetpwd);
            Audit(dbContext, user, "AUDIT_PASSWORD_RESET");
            try
            {
                dbContext.SaveChanges();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                logger.LogWarning("Password reset conflicted with another account change: {Error}", ex.Message);
                throw new AccountSecurityConflictException();
            }
        }

        // --- registration

        public async Task<bool> RequestRegistrationAsync(string email, string ipAddress, string locale, string captcha)
        {
            logger.LogDebug("Request registration for email addresss '{email}' and locale '{locale}' from IP address {ipAddress}...", email, locale, ipAddress);
            var opt = GetOptions();
            await ValidateCaptchaAsync(captcha, opt.FriendlyCaptchaConfig);
            if (!IsValidEmailAddress(email))
            {
                throw new InvalidEmailAddressException();
            }
            email = email.ToLowerInvariant();
            // setup: first user can register without confirmation and token
            var dbContext = GetDbContext();
            if (!dbContext.DbUsers.Any())
            {
                return true;
            }
            var user = dbContext.DbUsers.SingleOrDefault(u => u.Email == email);
            bool userEmailExists = user != null;
            if (userEmailExists)
            {
                throw new EmailAddressAlreadyRegisteredException();
            }
            var registration = dbContext.DbRegistrations.SingleOrDefault((r) => r.Email == email);
            if (registration != null)
            {
                if (string.IsNullOrEmpty(registration.Token))
                {
                    throw new EmailAddressNotConfirmedException();
                }
                return true;
            }
            var lastRequestedUtc = dbContext.DbRegistrations.Where((r) => r.IpAddress == ipAddress).Max((r) => r.RequestedUtc);
            if (lastRequestedUtc != null)
            {
                int min = Convert.ToInt32((DateTime.UtcNow - lastRequestedUtc.Value).TotalMinutes);
                if (min < opt.ResetPasswordTokenExpireMinutes)
                {
                    throw new EmailAddressRegistrationLockedException(opt.ResetPasswordTokenExpireMinutes - min);
                }
            }
            dbContext.DbRegistrations.Add(new DbRegistration
            {
                Email = email,
                RequestedUtc = DateTime.UtcNow,
                IpAddress = ipAddress,
                Locale = GetValidLocale(locale)
            });
            dbContext.SaveChanges();
            await SendRegistrationRequestEmailAsync(email, opt);
            return false;
        }

        public List<OutstandingRegistrationModel> GetOutstandingRegistrations(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Returns outstanding registrations...");
            if (!HasRole(user, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var dbContext = GetDbContext();
            var knownEmails = new HashSet<string>(dbContext.DbUsers.Select(u => u.Email).ToList());
            var confirmations = new List<OutstandingRegistrationModel>();
            var registrations = dbContext.DbRegistrations
                .Where(r => !knownEmails.Contains(r.Email))
                .Select(r => new { r.Email, r.RequestedUtc }).ToList();
            foreach (var registration in registrations)
            {
                confirmations.Add(new OutstandingRegistrationModel
                {
                    Email = registration.Email,
                    RequestedUtc = DbMynaContext.GetUtcDateTime(registration.RequestedUtc)
                });
            }
            return confirmations;
        }

        public async Task<string> ConfirmRegistrationAsync(string authenticationToken, OutstandingRegistrationModel confirmation)
        {
            var adminuser = GetUserFromToken(authenticationToken);
            var email = confirmation.Email.ToLowerInvariant();
            logger.LogDebug("Confirm registration for email addresss '{email}'...", confirmation.Email);
            if (!HasRole(adminuser, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var dbContext = GetDbContext();
            var emailUser = dbContext.DbUsers.SingleOrDefault(u => u.Email == email);
            if (emailUser != null)
            {
                throw new EmailAddressAlreadyRegisteredException();
            }
            var registration = dbContext.DbRegistrations.SingleOrDefault((r) => r.Email == email);
            if (registration == null)
            {
                throw new NoRegistrationRequestForEmailAddressException();
            }
            if (confirmation.Reject)
            {
                dbContext.DbRegistrations.Remove(registration);
                dbContext.SaveChanges();
                registration.Token = null;
            }
            else if (string.IsNullOrEmpty(registration.Token))
            {
                var pwdgen = new PwdGen
                {
                    Length = 6,
                    LowerCharacters = "",
                    Symbols = "",
                    Digits = "123456789",
                    UpperCharacters = "ABCDEFGHJKLMNPQRSTUVWXYZ",
                    MinDigits = 2,
                    MinUpperCharacters = 2,
                    MinLowerCharacters = 0,
                    MinSymbols = 0
                };
                registration.Token = pwdgen.Generate();
                registration.ConfirmedUtc = DateTime.UtcNow;
                registration.ConfirmedById = adminuser.Id;
                dbContext.SaveChanges();
            }
            var opt = GetOptions();
            if (confirmation.Notification)
            {
                await SendConfirmationRegistrationEmailAsync(registration, confirmation.Reject, email, opt, GetValidLocale(registration.Locale));
            }
            return registration.Token;
        }

        public UserModel RegisterUser(UserRegistrationModel registrationProfile)
        {
            logger.LogDebug("Register user '{username}', email '{email}'...", registrationProfile.Username, registrationProfile.Email);
            if (!IsValidUsername(registrationProfile.Username))
            {
                throw new InvalidUsernameException();
            }
            if (!IsValidEmailAddress(registrationProfile.Email))
            {
                throw new InvalidEmailAddressException();
            }
            if (string.IsNullOrEmpty(registrationProfile.Token))
            {
                throw new InvalidRegistrationCodeException();
            }
            var email = registrationProfile.Email.ToLowerInvariant();
            var loginName = registrationProfile.Username.ToLowerInvariant();
            var opt = GetOptions();
            // first user can register without token
            var dbContext = GetDbContext();
            var firstUser = dbContext.DbUsers.Count() == 0;
            if (!firstUser)
            {
                var registration = dbContext.DbRegistrations.SingleOrDefault((r) => r.Email == email);
                if (registration == null || registration.Token != registrationProfile.Token.ToUpperInvariant())
                {
                    throw new InvalidRegistrationCodeException();
                }
                var exsitingUser = GetDbUserByName(registrationProfile.Username);
                if (exsitingUser != null)
                {
                    throw new UsernameAlreadyUsedException();
                }
                exsitingUser = dbContext.DbUsers.SingleOrDefault(u => u.Email == email);
                if (exsitingUser != null)
                {
                    throw new EmailAddressAlreadyRegisteredException();
                }
            }
            if (!VerifyPasswordStrength(registrationProfile.Password))
            {
                throw new PasswordNotStrongEnoughException();
            }
            var pwdgen = new PwdGen { Length = 12 };
            var hasher = new PasswordHasher<string>();
            var hash = hasher.HashPassword(registrationProfile.Username, registrationProfile.Password);
            var user = new DbUser
            {
                Name = registrationProfile.Username,
                LoginName = loginName,
                Salt = pwdgen.Generate(),
                PasswordHash = hash,
                Email = email,
                Requires2FA = false,
                UseLongLivedToken = true,
                PinHash = null,
                AllowResetPassword = true,
                RegisteredUtc = DateTime.UtcNow,
                StorageQuota = 100 * 1024 * 1024, // 100 MB default storage
                LoginEnabled = true
            };
            // first user has the usermanager role
            List<string> roleNames = new();
            if (firstUser)
            {
                user.Roles = new List<DbRole>
                {
                    new DbRole { Name = "usermanager" }
                };
                roleNames.Add("usermanager");
            }
            dbContext.DbUsers.Add(user);
            dbContext.SaveChanges();
            var skatResults = dbContext.DbSkatResults
                .Where(r => r.Player1 == user.Name || r.Player2 == user.Name || r.Player3 == user.Name || r.Player4 == user.Name)
                .Select(r => r.Id);
            if (skatResults.Any())
            {
                foreach (var skatResultId in skatResults)
                {
                    dbContext.DbUserSkatResults.Add(new DbUserSkatResult { DbUserId = user.Id, DbSkatResultId = skatResultId });
                }
                dbContext.SaveChanges();
            }
            var userModel = new UserModel
            {
                Id = user.Id,
                Name = user.Name,
                Email = user.Email,
                LastLoginUtc = DbMynaContext.GetUtcDateTime(user.LastLoginTryUtc),
                Requires2FA = user.Requires2FA,
                UseLongLivedToken = user.UseLongLivedToken,
                UsePin = !string.IsNullOrEmpty(user.PinHash),
                AllowResetPassword = user.AllowResetPassword,
                RegisteredUtc = DbMynaContext.GetUtcDateTime(user.RegisteredUtc),
                PasswordManagerSalt = user.Salt,
                Photo = user.Photo,
                StorageQuota = user.StorageQuota,
                LoginEnabled = user.LoginEnabled,
                HasContacts = false,
                HasDiary = false,
                HasDocuments = false,
                HasNotes = false,
                HasPasswordManagerFile = user.PasswordFileId != null,
                Roles = roleNames,
                SecKey = GenerateSecKey()
            };
            return userModel;
        }

        // --- user management

        public string GetPhoto(string authenticationToken, string username)
        {
            logger.LogDebug("Get photo for username '{username}'...", username);
            var user = GetDbUserByName(username);
            if (user != null)
            {
                var dbContext = GetDbContext();
                var userPhoto = dbContext.DbUserPhotos.SingleOrDefault(photo => photo.DbUserId == user.Id);
                if (userPhoto != null)
                {
                    if (!TryGetPhotoContentId(user.Photo, out var photoId))
                    {
                        photoId = Guid.NewGuid();
                    }
                    var photoUrl = GetPhotoContentUrl(photoId, user.Id, userPhoto.UpdatedUtc);
                    if (!string.Equals(user.Photo, photoUrl, StringComparison.Ordinal))
                    {
                        user.Photo = photoUrl;
                        dbContext.SaveChanges();
                    }
                    if (user.AllowResetPassword)
                    {
                        return photoUrl;
                    }
                    if (!string.IsNullOrEmpty(authenticationToken))
                    {
                        GetUserFromToken(authenticationToken);
                        return photoUrl;
                    }
                }
                else if (!string.IsNullOrEmpty(user.Photo))
                {
                    if (user.AllowResetPassword)
                    {
                        return user.Photo;
                    }
                    if (!string.IsNullOrEmpty(authenticationToken))
                    {
                        GetUserFromToken(authenticationToken);
                        return user.Photo;
                    }
                }
            }
            return null;
        }

        public DownloadResult GetPhotoContent(string photoId, long userId)
        {
            logger.LogDebug("Get photo content for photo ID '{photoId}' and user ID {userId}...", photoId, userId);
            if (!Guid.TryParse(photoId, out var parsedPhotoId))
            {
                return null;
            }
            string cacheKey = $"photo-content-{userId}-{parsedPhotoId:D}";
            if (memoryCache.TryGetValue(cacheKey, out CachedPhotoContent cachedPhotoContent))
            {
                return CreatePhotoDownloadResult(cachedPhotoContent.Data, cachedPhotoContent.ContentType);
            }
            var dbContext = GetDbContext();
            var user = dbContext.DbUsers.SingleOrDefault(u => u.Id == userId);
            if (user == null || !TryGetPhotoContentId(user.Photo, out var pid) || pid != parsedPhotoId)
            {
                return null;
            }
            var userPhoto = dbContext.DbUserPhotos.SingleOrDefault(photo => photo.DbUserId == user.Id);
            if (userPhoto == null)
            {
                return null;
            }
            var contentType = string.IsNullOrEmpty(userPhoto.ContentType) ? "image/jpeg" : userPhoto.ContentType;
            var photoContent = new CachedPhotoContent
            {
                Data = userPhoto.Data,
                ContentType = contentType
            };
            var options = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(TimeSpan.FromMinutes(10))
                .SetSlidingExpiration(TimeSpan.FromMinutes(2));
            memoryCache.Set(cacheKey, photoContent, options);
            return CreatePhotoDownloadResult(photoContent.Data, photoContent.ContentType);
        }

        public void MigrateLegacyProfilePhotosToDatabase()
        {
            var dbContext = GetDbContext();
            if (dbContext.DbSettings.Any(s => s.Key == LegacyProfilePhotoMigrationSettingKey))
            {
                logger.LogInformation("Legacy profile photo migration already completed.");
                return;
            }
            logger.LogInformation("Start legacy profile photo migration...");
            int migratedCount = 0;
            int skippedCount = 0;
            var users = dbContext.DbUsers.Where(u => !string.IsNullOrEmpty(u.Photo)).ToList();
            foreach (var user in users)
            {
                if (!IsLegacyPhotoPath(user.Photo))
                {
                    skippedCount++;
                    continue;
                }
                if (!TryResolveLegacyPhotoFilePath(user.Photo, out var photoPath))
                {
                    logger.LogWarning("Skip legacy profile photo migration for user ID {userId}: file path '{photoPath}' not found.", user.Id, user.Photo);
                    skippedCount++;
                    continue;
                }
                byte[] imageData;
                try
                {
                    imageData = File.ReadAllBytes(photoPath);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Skip legacy profile photo migration for user ID {userId}: cannot read '{photoPath}'.", user.Id, photoPath);
                    skippedCount++;
                    continue;
                }
                if (imageData.Length == 0)
                {
                    skippedCount++;
                    continue;
                }
                var userPhoto = dbContext.DbUserPhotos.SingleOrDefault(photo => photo.DbUserId == user.Id);
                if (userPhoto == null)
                {
                    userPhoto = new DbUserPhoto { DbUserId = user.Id };
                    dbContext.DbUserPhotos.Add(userPhoto);
                }
                var updatedUtc = File.GetLastWriteTimeUtc(photoPath);
                if (updatedUtc == DateTime.MinValue)
                {
                    updatedUtc = DateTime.UtcNow;
                }
                userPhoto.ContentType = "image/jpeg";
                userPhoto.Data = imageData;
                userPhoto.UpdatedUtc = updatedUtc;
                user.Photo = GetPhotoContentUrl(Guid.NewGuid(), user.Id, userPhoto.UpdatedUtc);
                migratedCount++;
            }
            dbContext.DbSettings.Add(new DbSetting
            {
                Key = LegacyProfilePhotoMigrationSettingKey,
                Value = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            });
            try
            {
                dbContext.SaveChanges();
                logger.LogInformation("Legacy profile photo migration completed: {migratedCount} migrated, {skippedCount} skipped.", migratedCount, skippedCount);
            }
            catch (DbUpdateException ex) when (dbContext.DbSettings.Any(s => s.Key == LegacyProfilePhotoMigrationSettingKey))
            {
                logger.LogInformation(ex, "Legacy profile photo migration marker already exists, skipping duplicate startup migration run.");
            }
        }

        public bool IsRegisteredUsername(string username)
        {
            logger.LogDebug("Check whether username '{username}' is registered...", username);
            return GetDbUserByName(username) != null;
        }

        public string UploadPhoto(string authenticationToken, string contentType, Stream contentStream)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Upload photo...");
            using var stream = new MemoryStream();
            var buffer = new byte[81920];
            int bytesRead;
            while ((bytesRead = contentStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (stream.Length + bytesRead > 10 * 1024 * 1024)
                {
                    throw new FileTooLargeException();
                }
                stream.Write(buffer, 0, bytesRead);
            }
            var (imageBytes, photoContentType) = TransformPhoto(
                stream.ToArray(),
                !string.IsNullOrEmpty(contentType) && contentType.EndsWith("png", StringComparison.InvariantCultureIgnoreCase));
            var dbContext = GetDbContext();
            var userPhoto = dbContext.DbUserPhotos.SingleOrDefault(photo => photo.DbUserId == user.Id);
            if (userPhoto == null)
            {
                userPhoto = new DbUserPhoto { DbUserId = user.Id };
                dbContext.DbUserPhotos.Add(userPhoto);
            }
            userPhoto.ContentType = photoContentType;
            userPhoto.Data = imageBytes;
            userPhoto.UpdatedUtc = DateTime.UtcNow;
            user.Photo = GetPhotoContentUrl(Guid.NewGuid(), user.Id, userPhoto.UpdatedUtc);
            dbContext.SaveChanges();
            return user.Photo;
        }

        public bool DeletePhoto(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Delete photo...");
            var dbContext = GetDbContext();
            var userPhoto = dbContext.DbUserPhotos.SingleOrDefault(photo => photo.DbUserId == user.Id);
            if (userPhoto != null || !string.IsNullOrEmpty(user.Photo))
            {
                if (userPhoto != null)
                {
                    dbContext.DbUserPhotos.Remove(userPhoto);
                }
                user.Photo = null;
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public DbUser GetUserFromToken(string authenticationToken, bool useLongLivedToken = false)
        {
            logger.LogDebug("Get user from token, use long lived token: {useLongLivedToken}.", useLongLivedToken);
            var opt = GetOptions();
            if (!ValidateToken(authenticationToken, opt, useLongLivedToken))
            {
                logger.LogDebug("Token is invalid.");
                throw new InvalidTokenException();
            }
            var tokenHandler = new JwtSecurityTokenHandler();
            var securityToken = tokenHandler.ReadToken(authenticationToken) as JwtSecurityToken;
            var claim = securityToken.Claims.FirstOrDefault(claim => claim.Type == "unique_name");
            if (claim == null)
            {
                logger.LogDebug("Claim type 'unique_name' not found.");
                throw new InvalidTokenException();
            }
            var dbContext = GetDbContext();
            var loginName = claim.Value.ToLowerInvariant();
            var user = dbContext.DbUsers.SingleOrDefault(u => u.LoginName == loginName);
            if (user == null)
            {
                logger.LogDebug("Invalid username in token.");
                throw new InvalidTokenException();
            }
            if (!user.LoginEnabled)
            {
                logger.LogDebug("Login is disabled.");
                throw new InvalidTokenException();
            }
            if (user.LogoutUtc > securityToken.IssuedAt || !HasCurrentSessionVersion(securityToken, user))
            {
                logger.LogDebug("Token is expired or revoked.");
                throw new InvalidTokenException();
            }
            if (!useLongLivedToken && user.Requires2FA)
            {
                var amr = securityToken.Claims.FirstOrDefault(claim => claim.Type == "amr");
                if (amr != null)
                {
                    logger.LogDebug("2FA Token is required.");
                    throw new Requires2FAException();
                }
            }
            return user;
        }

        public DbUser VerifyPasskeyPassword(string authenticationToken, string password, string ipAddress)
        {
            var user = GetUserFromToken(authenticationToken);
            var dbContext = GetDbContext();
            var opt = GetOptions();
            var loginIpAddress = CheckLoginIpAddress(dbContext, user, ipAddress, opt);
            var hasher = new PasswordHasher<string>();
            if (hasher.VerifyHashedPassword(user.Name, user.PasswordHash, password) == PasswordVerificationResult.Failed)
            {
                loginIpAddress.Failed += 1;
                dbContext.SaveChanges();
                if (loginIpAddress.Failed >= opt.MaxLoginTryCount)
                {
                    throw new UnauthorizedAndLockedException();
                }
                throw new InvalidOldPasswordException();
            }
            loginIpAddress.Failed = 0;
            dbContext.SaveChanges();
            return user;
        }

        public List<PasskeyModel> GetPasskeys(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            var legacyRelyingPartyId = passkeyFidoFactory.GetLegacyRelyingPartyId();
            return GetDbContext().DbUserPasskeys.AsNoTracking()
                .Where(p => p.DbUserId == user.Id)
                .OrderBy(p => p.CreatedUtc).ThenBy(p => p.Id)
                .Select(p => new PasskeyModel
                {
                    Id = p.Id,
                    Name = p.Name,
                    RelyingPartyId = p.RelyingPartyId ?? legacyRelyingPartyId,
                    CreatedUtc = p.CreatedUtc,
                    LastUsedUtc = p.LastUsedUtc,
                    BackupEligible = p.BackupEligible,
                    BackupState = p.BackupState
                }).ToList();
        }

        public void RenamePasskey(string authenticationToken, long id, string name)
        {
            var user = GetUserFromToken(authenticationToken);
            var dbContext = GetDbContext();
            var passkey = dbContext.DbUserPasskeys.SingleOrDefault(p => p.Id == id && p.DbUserId == user.Id)
                ?? throw new PasskeyNotFoundException();
            passkey.Name = name;
            SavePasskeyChange(dbContext);
        }

        public void RemovePasskey(string authenticationToken, long id, string password, string ipAddress)
        {
            var user = VerifyPasskeyPassword(authenticationToken, password, ipAddress);
            var dbContext = GetDbContext();
            var passkey = dbContext.DbUserPasskeys.SingleOrDefault(p => p.Id == id && p.DbUserId == user.Id)
                ?? throw new PasskeyNotFoundException();
            dbContext.DbUserPasskeys.Remove(passkey);
            Audit(dbContext, user, "AUDIT_PASSKEY_REMOVED_1", id.ToString(CultureInfo.InvariantCulture));
            SavePasskeyChange(dbContext);
        }

        private static void SavePasskeyChange(DbMynaContext dbContext)
        {
            try
            {
                dbContext.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new PasskeyNotFoundException();
            }
        }

        public async Task SecureAccountAsync(string authenticationToken, string password, string ipAddress, string locale, CancellationToken cancellationToken)
        {
            var user = VerifyPasskeyPassword(authenticationToken, password, ipAddress);
            var dbContext = GetDbContext();
            var opt = GetOptions();
            var template = GetEmailTemplateConfig("TemplateIdAccountSecured", opt, GetValidLocale(locale, dbContext, user.Email));
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            await dbContext.Entry(user).ReloadAsync(cancellationToken);
            user = GetUserFromToken(authenticationToken);
            if (new PasswordHasher<string>().VerifyHashedPassword(user.Name, user.PasswordHash, password) == PasswordVerificationResult.Failed)
            {
                throw new InvalidOldPasswordException();
            }
            user.SessionVersion = checked(user.SessionVersion + 1);
            Audit(dbContext, user, "AUDIT_ACCOUNT_SECURED");
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                logger.LogWarning("Securing the account conflicted with another account change: {Error}", ex.Message);
                throw new AccountSecurityConflictException();
            }
            await dbContext.DbUserPasskeys.Where(p => p.DbUserId == user.Id).ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (template != null)
            {
                var text = template.PlainText.Replace("{{Name}}", user.Name).Replace("{{IPAddress}}", ipAddress);
                await SendEmail(template.Subject, user.Email, text, opt);
            }
        }

        public bool HasRole(DbUser user, string roleName)
        {
            logger.LogDebug("Has user '{name}' role '{roleName}'.", user.Name, roleName);
            if (user.Roles == null)
            {
                var dbContext = GetDbContext();
                dbContext.Entry(user).Collection(user => user.Roles).Load();
            }
            foreach (var role in user.Roles)
            {
                if (role.Name == roleName)
                {
                    return true;
                }
            }
            return false;
        }

        public UserModel GetUser(string authenticationToken, bool details = false)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Get user, details: {details}...", details);
            var userModel = new UserModel
            {
                Id = user.Id,
                Name = user.Name,
                Email = user.Email,
                LastLoginUtc = DbMynaContext.GetUtcDateTime(user.LastLoginTryUtc),
                Requires2FA = user.Requires2FA,
                UseLongLivedToken = user.UseLongLivedToken,
                UsePin = !string.IsNullOrEmpty(user.PinHash),
                AllowResetPassword = user.AllowResetPassword,
                RegisteredUtc = DbMynaContext.GetUtcDateTime(user.RegisteredUtc),
                PasswordManagerSalt = user.Salt,
                Photo = user.Photo,
                StorageQuota = user.StorageQuota,
                LoginEnabled = user.LoginEnabled,
                HasContacts = false,
                HasDiary = false,
                HasDocuments = false,
                HasNotes = false,
                HasPasswordManagerFile = user.PasswordFileId != null,
                SecKey = user.SecKey
            };
            var dbContext = GetDbContext();
            if (string.IsNullOrEmpty(userModel.SecKey))
            {
                // upgrade on the fly
                user.SecKey = GenerateSecKey();
                dbContext.SaveChanges();
                userModel.SecKey = user.SecKey;
            }
            userModel.Roles = dbContext.DbRoles.Where(r => r.DbUserId == user.Id).Select(r => r.Name).ToList();
            if (details)
            {
                var sum = dbContext.DbDocItems.Where(item => item.Type == DbDocItemType.Item && item.OwnerId == user.Id).Sum(item => item.Size);
                userModel.UsedStorage = sum;
                userModel.HasContacts = dbContext.DbDocItems.Any(item => item.OwnerId == user.Id && item.Type == DbDocItemType.Contacts);
                userModel.HasDiary = dbContext.DbDiaries.Any(item => item.DbUserId == user.Id);
                userModel.HasDocuments = dbContext.DbDocItems.Any(item => item.OwnerId == user.Id && (item.Type == DbDocItemType.Item || item.Type == DbDocItemType.Folder));
                userModel.HasNotes = dbContext.DbNotes.Any(item => item.DbUserId == user.Id);
            }
            return userModel;
        }

        public bool UnlockUser(string authenticationToken, string username)
        {
            var adminuser = GetUserFromToken(authenticationToken);
            logger.LogDebug("Unlock username '{username}'...", username);
            if (!HasRole(adminuser, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var dbContext = GetDbContext();
            var loginName = username.ToLowerInvariant();
            var user = dbContext.DbUsers.SingleOrDefault(u => u.LoginName == loginName);
            if (user == null)
            {
                throw new InvalidUsernameException();
            }
            var opt = GetOptions();
            var failedIpAddresses = dbContext.DbLoginIpAddresses
                .Where(ip => ip.DbUserId == user.Id && ip.Failed >= opt.MaxLoginTryCount);
            if (failedIpAddresses.Any())
            {
                foreach (var ip in failedIpAddresses)
                {
                    ip.Failed = 0;
                }
                Audit(dbContext, user, "AUDIT_ADMIN_UNLOCK_1", adminuser.Id.ToString(CultureInfo.InvariantCulture));
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public User2FAKeyModel GenerateUser2FAKey(string authenticationToken, bool forceNew)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Generate user secret key for two factor authentication, forceNew: {forceNew}...", forceNew);
            if (user.Requires2FA)
            {
                throw new TwoFactorAuthenticationAlreadyActivated();
            }
            if (forceNew || string.IsNullOrEmpty(user.TOTPKey))
            {
                var sharedSecret = RandomNumberGenerator.GetBytes(10);
                var totpKey = ConvertExtension.ToBase32String(sharedSecret);
                user.TOTPKey = totpKey;
                var dbContext = GetDbContext();
                dbContext.SaveChanges();
            }
            var opt = GetOptions();
            return new User2FAKeyModel
            {
                Issuer = opt.TOTPConfig.Issuer,
                SecretKey = user.TOTPKey
            };
        }

        public bool EnableUser2FA(string authenticationToken, string totp)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Enable user two factor authentication...");
            if (!user.Requires2FA && !string.IsNullOrEmpty(user.TOTPKey))
            {
                var opt = GetOptions();
                if (TOTP.IsValid(totp, user.TOTPKey, opt.TOTPConfig.ValidSeconds))
                {
                    user.Requires2FA = true;
                    var dbContext = GetDbContext();
                    Audit(dbContext, user, "AUDIT_2FA_ENABLED");
                    dbContext.SaveChanges();
                    return true;
                }
            }
            return false;
        }

        public bool DisableUser2FA(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Disable user two factor authentication...");
            if (user.Requires2FA || !string.IsNullOrEmpty(user.TOTPKey))
            {
                var wasEnabled = user.Requires2FA;
                user.Requires2FA = false;
                user.TOTPKey = "";
                var dbContext = GetDbContext();
                Audit(dbContext, user, wasEnabled ? "AUDIT_2FA_DISABLED" : "AUDIT_2FA_SETUP_CLEARED");
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public string UpdateUserUseLongLivedToken(string authenticationToken, bool useLongLivedToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update user long-lived token usage to {useLongLivedToken}...", useLongLivedToken);
            if (user.UseLongLivedToken != useLongLivedToken)
            {
                user.PinHash = null;
                user.UseLongLivedToken = useLongLivedToken;
                var dbContext = GetDbContext();
                dbContext.SaveChanges();
                if (user.UseLongLivedToken)
                {
                    return GenerateLongLivedToken(user, GetOptions());
                }
            }
            return "";
        }

        public bool UpdateUserPin(string authenticationToken, string pin)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update user pin...");
            if (!user.UseLongLivedToken)
            {
                logger.LogDebug("User not configured for long lived token usage.");
                throw new InvalidTokenException();
            }
            var dbContext = GetDbContext();
            string pinHash = null;
            if (!string.IsNullOrEmpty(pin))
            {
                var hasher = new PasswordHasher<string>();
                pinHash = hasher.HashPassword(user.Name, pin);
            }
            if (pinHash != user.PinHash)
            {
                user.PinHash = pinHash;
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool UpdateUserAllowResetPassword(string authenticationToken, bool allowResetPassword)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update user allow reset password to {allowResetPassword}...", allowResetPassword);
            if (user.AllowResetPassword != allowResetPassword)
            {
                user.AllowResetPassword = allowResetPassword;
                var dbContext = GetDbContext();
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool UpdateUsername(string authenticationToken, string username)
        {
            if (!IsValidUsername(username))
            {
                throw new InvalidUsernameException();
            }
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update user name to {username}", username);
            var dbContext = GetDbContext();
            if (username != user.Name)
            {
                var existingUser = GetDbUserByName(username);
                if (existingUser != null && user.Id != existingUser.Id)
                {
                    throw new UsernameAlreadyUsedException();
                }
                user.Name = username;
                user.LoginName = username.ToLowerInvariant();
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool UpdateUserEmailAddress(string authenticationToken, string emailAddress)
        {
            if (!IsValidEmailAddress(emailAddress))
            {
                throw new InvalidEmailAddressException();
            }
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update user email address to {emailAddress}", emailAddress);
            emailAddress = emailAddress.ToLowerInvariant();
            if (emailAddress != user.Email)
            {
                var dbContext = GetDbContext();
                if (dbContext.DbUsers.Any((user) => user.Email == emailAddress))
                {
                    throw new EmailAddressAlreadyRegisteredException();
                }
                user.Email = emailAddress;
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool UpdateUserRole(string authenticationToken, UserUpdateRoleModel model)
        {
            var adminuser = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update role '{roleName}' for user '{username}', set assigned to {assigned}...", model.RoleName, model.Username, model.Assigned);
            if (!HasRole(adminuser, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var changed = false;
            var dbContext = GetDbContext();
            var loginName = model.Username.ToLowerInvariant();
            var user = dbContext.DbUsers
                .Include((u) => u.Roles)
                .SingleOrDefault((u) => u.LoginName == loginName);
            if (user == null)
            {
                throw new InvalidUsernameException();
            }
            var role = dbContext.DbRoles.SingleOrDefault((r) => r.DbUserId == user.Id && r.Name == model.RoleName);
            if (model.Assigned && role == null)
            {
                user.Roles.Add(new DbRole { DbUserId = user.Id, Name = model.RoleName });
                changed = true;
            }
            else if (!model.Assigned && role != null)
            {
                if (role.Name == "usermanager")
                {
                    if (adminuser.Id == user.Id)
                    {
                        throw new SelfRemoveUserManagerRoleException();
                    }
                    var cntUserManagers = dbContext.DbRoles.Count((r) => r.Name == "usermanager");
                    if (cntUserManagers == 1)
                    {
                        throw new UserManagerRequiredException();
                    }
                }
                user.Roles.Remove(role);
                changed = true;
            }
            if (changed)
            {
                Audit(dbContext, user, model.Assigned ? "AUDIT_ADMIN_ROLE_ADDED_1_2" : "AUDIT_ADMIN_ROLE_REMOVED_1_2",
                    model.RoleName, adminuser.Id.ToString(CultureInfo.InvariantCulture));
                dbContext.SaveChanges();
            }
            return changed;
        }

        public bool UpdateUserStorageQuota(string authenticationToken, long userId, long quota)
        {
            if (quota < 2 * 1024 * 1024 || quota > 1000 * 1024 * 1024)
            {
                throw new InvalidStorageQuotaException();
            }
            var adminuser = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update storage quota for user ID {userId} to {quota}...", userId, quota);
            if (!HasRole(adminuser, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var dbContext = GetDbContext();
            var user = dbContext.DbUsers.SingleOrDefault((u) => u.Id == userId);
            if (user != null && user.StorageQuota != quota)
            {
                user.StorageQuota = quota;
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool UpdateUserLoginEnabled(string authenticationToken, long userId, bool loginEnabled)
        {
            var adminuser = GetUserFromToken(authenticationToken);
            logger.LogDebug("Update login enabled for user ID {userId} to {loginEnabled}...", userId, loginEnabled);
            if (!HasRole(adminuser, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var dbContext = GetDbContext();
            var user = dbContext.DbUsers.SingleOrDefault((u) => u.Id == userId);
            if (user != null && user.LoginEnabled != loginEnabled)
            {
                if (adminuser.Id == user.Id && !loginEnabled)
                {
                    throw new SelfUpdateLoginEnabledException();
                }
                user.LoginEnabled = loginEnabled;
                Audit(dbContext, user, loginEnabled ? "AUDIT_ADMIN_LOGIN_ENABLED_1" : "AUDIT_ADMIN_LOGIN_DISABLED_1",
                    adminuser.Id.ToString(CultureInfo.InvariantCulture));
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public async Task<bool> ResetUserTwoFactorAsync(string authenticationToken, long userId, string locale, CancellationToken cancellationToken)
        {
            var administrator = GetUserFromToken(authenticationToken);
            if (!HasRole(administrator, "usermanager")) throw new AccessDeniedPermissionException();
            if (administrator.Id == userId) throw new SelfResetTwoFactorException();
            var dbContext = GetDbContext();
            var user = await dbContext.DbUsers.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
                ?? throw new InvalidUsernameException();
            if (!user.Requires2FA && string.IsNullOrEmpty(user.TOTPKey)) return false;
            var opt = GetOptions();
            var template = GetEmailTemplateConfig("TemplateIdAdminTwoFactorReset", opt, GetValidLocale(locale, dbContext, user.Email));
            user.Requires2FA = false;
            user.TOTPKey = "";
            user.SessionVersion = checked(user.SessionVersion + 1);
            Audit(dbContext, user, "AUDIT_ADMIN_RESET_2FA_1", administrator.Id.ToString(CultureInfo.InvariantCulture));
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                logger.LogWarning("Administrator two-factor reset conflicted with another account change: {Error}", ex.Message);
                throw new AccountSecurityConflictException();
            }
            if (template != null)
            {
                var text = template.PlainText.Replace("{{Name}}", user.Name);
                await SendEmail(template.Subject, user.Email, text, opt);
            }
            return true;
        }

        public long GetUsedStorage(string authenticationToken, long userId)
        {
            var adminuser = GetUserFromToken(authenticationToken);
            logger.LogDebug("Get used storage for user ID {userId}...", userId);
            if (!HasRole(adminuser, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var dbContext = GetDbContext();
            var sum = dbContext.DbDocItems.Where(item => item.Type == DbDocItemType.Item && item.OwnerId == userId).Sum(item => item.Size);
            return sum;
        }

        public List<UserModel> GetUsers(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Get users...");
            if (!HasRole(user, "usermanager"))
            {
                throw new AccessDeniedPermissionException();
            }
            var ret = new List<UserModel>();
            var opt = GetOptions();
            var dbContext = GetDbContext();
            var users = dbContext.DbUsers.Include(u => u.Roles).OrderBy(u => u.Name);
            var userModelMap = new Dictionary<long, UserModel>();
            foreach (var u in users)
            {
                var userModel = new UserModel
                {
                    Id = u.Id,
                    Name = u.Name,
                    Email = u.Email,
                    LastLoginUtc = DbMynaContext.GetUtcDateTime(u.LastLoginTryUtc),
                    RegisteredUtc = DbMynaContext.GetUtcDateTime(u.RegisteredUtc),
                    Photo = u.Photo,
                    StorageQuota = u.StorageQuota,
                    LoginEnabled = u.LoginEnabled,
                    Roles = u.Roles.Select(r => r.Name).ToList()
                };
                userModelMap[u.Id] = userModel;
                ret.Add(userModel);
            }
            var lockedUserIds = dbContext.DbLoginIpAddresses.Where(ip => ip.Failed >= opt.MaxLoginTryCount).Select(ip => ip.DbUserId);
            foreach (var userId in lockedUserIds)
            {
                if (userModelMap.TryGetValue(userId, out var userModel))
                {
                    userModel.AccountLocked = true;
                }
            }
            return ret;
        }

        // --- authentication

        public object StartPasskeyAuthentication(string ipAddress, string origin)
        {
            var party = passkeyFidoFactory.Create(origin, false);
            var options = party.Fido.GetAssertionOptions(new GetAssertionOptionsParams
            {
                AllowedCredentials = [],
                UserVerification = UserVerificationRequirement.Required
            });
            var authenticationId = passkeyAuthenticationStore.Add(ipAddress, options, party.RelyingPartyId, party.Origin);
            using var json = JsonDocument.Parse(options.ToJson());
            return new { AuthenticationId = authenticationId, PublicKey = json.RootElement.Clone() };
        }

        public async Task<AuthenticationResponseModel> AuthenticatePasskeyAsync(PasskeyAuthenticationModel authentication, string ipAddress, string origin, string locale, CancellationToken cancellationToken)
        {
            var party = passkeyFidoFactory.Create(origin, false);
            var challenge = passkeyAuthenticationStore.Take(authentication.AuthenticationId, party.Origin);
            if (!string.Equals(challenge.RelyingPartyId, party.RelyingPartyId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidPasskeyAuthenticationException();
            }
            var assertion = authentication.Credential;
            if (assertion?.RawId == null || assertion.RawId.Length == 0 || assertion.RawId.Length > 1023 ||
                assertion.Response?.UserHandle == null || assertion.Response.UserHandle.Length is 0 or > 64)
            {
                throw new InvalidPasskeyAuthenticationException();
            }

            try
            {
                return await VerifyPasskeyAndSignInAsync(authentication, assertion, challenge.Options, party.Fido,
                    challenge.RelyingPartyId, ipAddress, locale, cancellationToken);
            }
            catch (AccountLockedException)
            {
                throw new InvalidPasskeyAuthenticationException();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                logger.LogWarning("Passkey authentication conflicted with an account change: {Error}", ex.Message);
                throw new PasskeyAuthenticationUnavailableException();
            }
            catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected)
            {
                logger.LogWarning("Passkey authentication transaction conflicted: {SqlState}", ex.SqlState);
                throw new PasskeyAuthenticationUnavailableException();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
            {
                logger.LogWarning("Passkey authentication transaction conflicted: {SqlState}", ((PostgresException)ex.InnerException).SqlState);
                throw new PasskeyAuthenticationUnavailableException();
            }
            catch (InvalidOperationException ex) when (
                ex.InnerException is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected } } ||
                ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
            {
                logger.LogWarning("Passkey authentication transaction conflicted: {Error}", ex.Message);
                throw new PasskeyAuthenticationUnavailableException();
            }
        }

        private async Task<AuthenticationResponseModel> VerifyPasskeyAndSignInAsync(PasskeyAuthenticationModel authentication, AuthenticatorAssertionRawResponse assertion, AssertionOptions options, Fido2 fido, string relyingPartyId, string ipAddress, string locale, CancellationToken cancellationToken)
        {
            var dbContext = GetDbContext();
            // Reject a concurrent credential or account update instead of signing in from stale state.
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var passkey = await dbContext.DbUserPasskeys
                .SingleOrDefaultAsync(p => p.CredentialId == assertion.RawId, cancellationToken);
            if (passkey == null || !string.Equals(passkey.RelyingPartyId ?? passkeyFidoFactory.GetLegacyRelyingPartyId(),
                relyingPartyId, StringComparison.OrdinalIgnoreCase)) throw new InvalidPasskeyAuthenticationException();
            var user = await dbContext.DbUsers.SingleOrDefaultAsync(u => u.Id == passkey.DbUserId, cancellationToken);
            if (user == null || user.PasskeyUserHandle == null || passkey.SignCount < 0 || passkey.SignCount > uint.MaxValue)
            {
                throw new InvalidPasskeyAuthenticationException();
            }

            VerifyAssertionResult result;
            try
            {
                result = await fido.MakeAssertionAsync(new MakeAssertionParams
                {
                    AssertionResponse = assertion,
                    OriginalOptions = options,
                    StoredPublicKey = passkey.PublicKey,
                    StoredSignatureCounter = (uint)passkey.SignCount,
                    IsUserHandleOwnerOfCredentialIdCallback = (args, _) => Task.FromResult(
                        args.CredentialId.AsSpan().SequenceEqual(passkey.CredentialId) &&
                        args.UserHandle.AsSpan().SequenceEqual(user.PasskeyUserHandle))
                }, cancellationToken);
                var parsed = AuthenticatorAssertionResponse.Parse(assertion);
                if (parsed.AuthenticatorData.IsBackupEligible != passkey.BackupEligible)
                {
                    throw new InvalidPasskeyAuthenticationException();
                }
            }
            catch (Fido2VerificationException ex)
            {
                logger.LogWarning("Passkey authentication verification failed: {Error}", ex.Message);
                throw new InvalidPasskeyAuthenticationException();
            }

            if (!user.LoginEnabled) throw new InvalidPasskeyAuthenticationException();
            var opt = GetOptions();
            var loginIpAddress = CheckLoginIpAddress(dbContext, user, ipAddress, opt);
            var now = DateTime.UtcNow;
            passkey.SignCount = result.SignCount;
            passkey.BackupState = result.IsBackedUp;
            passkey.LastUsedUtc = now;
            loginIpAddress.Failed = 0;
            loginIpAddress.Succeeded += 1;
            user.LoginTries += 1;
            user.LastLoginTryUtc = now;
            var (auditParam, sendLoginWarning) = TrackLoginClient(dbContext, user, authentication.ClientUUID, authentication.ClientName, ipAddress);
            Audit(dbContext, user, "AUDIT_LOGIN_PASSKEY_1", auditParam);
            var response = new AuthenticationResponseModel
            {
                Token = GenerateToken(user, opt, false),
                RequiresPass2 = false,
                Username = user.Name,
                LongLivedToken = user.UseLongLivedToken ? GenerateLongLivedToken(user, opt) : null
            };
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (sendLoginWarning)
            {
                await SendSecurityWarningEmailAsync(user, ipAddress, opt, GetValidLocale(locale, dbContext, user.Email));
            }
            return response;
        }

        public async Task<AuthenticationResponseModel> AuthenticateAsync(AuthenticationModel authentication, string ipAddress, string locale)
        {
            logger.LogDebug("Authenticate '{username}', locale '{locale}' with client IP address {ipAddress}...", authentication.Username, locale, ipAddress);
            var opt = GetOptions();
            var user = GetDbUserByName(authentication.Username);
            if (user == null)
            {
                PasswordHasher.VerifyHashedPassword("unknown-user", DummyPasswordHash, authentication.Password);
                throw new InvalidCredentialsException();
            }
            if (!user.LoginEnabled)
            {
                PasswordHasher.VerifyHashedPassword(user.Name, user.PasswordHash, authentication.Password);
                throw new InvalidCredentialsException();
            }
            var dbContext = GetDbContext();
            DbLoginIpAddress loginIpAddress;
            try
            {
                loginIpAddress = CheckLoginIpAddress(dbContext, user, ipAddress, opt);
            }
            catch (AccountLockedException)
            {
                PasswordHasher.VerifyHashedPassword(user.Name, user.PasswordHash, authentication.Password);
                throw new InvalidCredentialsException();
            }
            var verifyResult = PasswordHasher.VerifyHashedPassword(user.Name, user.PasswordHash, authentication.Password);
            if (verifyResult == PasswordVerificationResult.Failed)
            {
                loginIpAddress.Failed += 1;
                dbContext.SaveChanges();
                throw new InvalidCredentialsException();
            }
            else if (verifyResult == PasswordVerificationResult.SuccessRehashNeeded)
            {
                user.PasswordHash = PasswordHasher.HashPassword(user.Name, authentication.Password);
            }
            // migration scenario, disable 2FA if TOTPKey is missing
            if (user.Requires2FA && string.IsNullOrEmpty(user.TOTPKey))
            {
                user.Requires2FA = false;
            }
            var token = GenerateToken(user, opt, user.Requires2FA);
            loginIpAddress.Succeeded += 1;
            if (loginIpAddress.Failed > 0)
            {
                loginIpAddress.Failed = 0;
            }
            string auditAction;
            if (!user.Requires2FA)
            {
                user.LoginTries += 1;
                user.LastLoginTryUtc = DateTime.UtcNow;
                auditAction = "AUDIT_LOGIN_BASIC_1";
            }
            else
            {
                auditAction = "AUDIT_LOGIN_BASIC_2FA_1";
            }
            var (auditParam, sendLoginWarning) = TrackLoginClient(dbContext, user, authentication.ClientUUID, authentication.ClientName, ipAddress);
            Audit(dbContext, user, auditAction, auditParam);
            dbContext.SaveChanges();
            var ret = new AuthenticationResponseModel { Token = token, RequiresPass2 = user.Requires2FA };
            if (!user.Requires2FA && user.UseLongLivedToken)
            {
                ret.LongLivedToken = GenerateLongLivedToken(user, opt);
            }
            // send security warning email if the an unknown client has been used to login
            if (sendLoginWarning)
            {
                await SendSecurityWarningEmailAsync(user, ipAddress, opt, GetValidLocale(locale, dbContext, user.Email));
            }
            return ret;
        }

        public AuthenticationResponseModel AuthenticateTOTP(string token, string totp, string ipAddress)
        {
            logger.LogDebug("Authenticate using Time-Based One-Time Password (TOTP) for IP address {ipAddress}...", ipAddress);
            var opt = GetOptions();
            if (!ValidateToken(token, opt)) // verify pass 1
            {
                throw new InvalidTokenException();
            }
            var tokenHandler = new JwtSecurityTokenHandler();
            var securityToken = tokenHandler.ReadToken(token) as JwtSecurityToken;
            var amr = securityToken.Claims.FirstOrDefault(claim => claim.Type == "amr");
            var claim = securityToken.Claims.FirstOrDefault(claim => claim.Type == "unique_name");
            if (claim == null || amr?.Value != "2fa")
            {
                logger.LogDebug("Claim type 'unique_name' not found or not a 2FA token.");
                throw new InvalidTokenException();
            }
            var dbContext = GetDbContext();
            var loginName = claim.Value.ToLowerInvariant();
            var user = dbContext.DbUsers.SingleOrDefault(u => u.LoginName == loginName);
            if (user == null || string.IsNullOrEmpty(user.TOTPKey))
            {
                logger.LogDebug("User from token not found or TOTP token not configured.");
                throw new InvalidTokenException();
            }
            if (user.LogoutUtc > securityToken.IssuedAt || !HasCurrentSessionVersion(securityToken, user))
            {
                logger.LogDebug("Token is expired or revoked.");
                throw new InvalidTokenException();
            }
            var loginIpAddress = CheckLoginIpAddress(dbContext, user, ipAddress, opt);
            if (!TOTP.IsValid(totp, user.TOTPKey, opt.TOTPConfig.ValidSeconds)) // verify pass 2
            {
                logger.LogDebug("Token is not valid anymore.");
                loginIpAddress.Failed += 1;
                if (loginIpAddress.Failed >= opt.MaxLoginTryCount)
                {
                    // invalidate all tokens => logout on all devices
                    user.LogoutUtc = DateTime.UtcNow;
                }
                dbContext.SaveChanges();
                if (loginIpAddress.Failed >= opt.MaxLoginTryCount)
                {
                    throw new InvalidSecurityCodeAndLockedException();
                }
                throw new InvalidSecurityCodeException();
            }
            var ret = new AuthenticationResponseModel
            {
                Token = GenerateToken(user, opt, false),
                RequiresPass2 = true
            };
            if (user.UseLongLivedToken)
            {
                ret.LongLivedToken = GenerateLongLivedToken(user, opt);
            }
            loginIpAddress.Failed = 0;
            user.LoginTries += 1;
            user.LastLoginTryUtc = DateTime.UtcNow;
            Audit(dbContext, user, "AUDIT_LOGIN_2FA_1", loginIpAddress.IpAddress);
            dbContext.SaveChanges();
            return ret;
        }

        public AuthenticationResponseModel AuthenticateLongLivedToken(string longLivedToken, string clientUUID, string ipAddress)
        {
            logger.LogDebug("Authenticate long lived token for IP address {ipAddress}...", ipAddress);
            var user = GetUserFromToken(longLivedToken, true);
            if (!user.UseLongLivedToken)
            {
                logger.LogDebug("User not configured for long lived token usage.");
                throw new InvalidTokenException();
            }
            var opt = GetOptions();
            var dbContext = GetDbContext();
            var loginIpAddress = CheckLoginIpAddress(dbContext, user, ipAddress, opt);
            var auditParam = $"{loginIpAddress.IpAddress}";
            if (!string.IsNullOrEmpty(clientUUID))
            {
                var userClient = dbContext.DbUserClients.SingleOrDefault(client => client.DbUserId == user.Id && client.ClientUUID == clientUUID);
                if (userClient != null)
                {
                    auditParam += $" [{userClient.ClientName},{userClient.ClientUUID}]";
                }
            }
            if (!string.IsNullOrEmpty(user.PinHash))
            {
                Audit(dbContext, user, "AUDIT_LOGIN_LLTOKEN_PIN_1", auditParam);
                dbContext.SaveChanges();
                return new AuthenticationResponseModel { RequiresPin = true };
            }
            user.LastLoginTryUtc = loginIpAddress.LastUsedUtc;
            user.LoginTries += 1;
            loginIpAddress.Failed = 0;
            loginIpAddress.Succeeded += 1;
            Audit(dbContext, user, "AUDIT_LOGIN_LLTOKEN_1", auditParam);
            dbContext.SaveChanges();
            var ret = new AuthenticationResponseModel
            {
                Token = GenerateToken(user, opt, false),
                LongLivedToken = GenerateLongLivedToken(user, opt),
                RequiresPass2 = false,
                Username = user.Name
            };
            return ret;
        }

        public AuthenticationResponseModel AuthenticatePin(string longLivedToken, string pin, string ipAddress)
        {
            logger.LogDebug("Authenticate with PIN for IP address {ipAddress}...", ipAddress);
            var user = GetUserFromToken(longLivedToken, true);
            if (!user.UseLongLivedToken)
            {
                logger.LogDebug("User not configured for long lived token usage.");
                throw new InvalidTokenException();
            }
            var dbContext = GetDbContext();
            var loginIpAddress = dbContext.DbLoginIpAddresses
                .SingleOrDefault(ip => ip.DbUserId == user.Id && ip.IpAddress == ipAddress);
            if (loginIpAddress == null)
            {
                CleanupLoginIpAddress(dbContext, user.Id);
                loginIpAddress = new DbLoginIpAddress { DbUserId = user.Id, IpAddress = ipAddress };
                dbContext.DbLoginIpAddresses.Add(loginIpAddress);
            }
            var opt = GetOptions();
            var hasher = new PasswordHasher<string>();
            var verifyResult = hasher.VerifyHashedPassword(user.Name, user.PinHash, pin);
            if (verifyResult == PasswordVerificationResult.Failed)
            {
                bool logout = false;
                loginIpAddress.Failed += 1;
                if (loginIpAddress.Failed >= opt.MaxLoginTryCount)
                {
                    // invalidate all tokens => logout on all devices
                    user.LogoutUtc = DateTime.UtcNow;
                    loginIpAddress.Failed = 0;
                    logout = true;
                }
                dbContext.SaveChanges();
                if (logout)
                {
                    throw new InvalidPinLogoutException();
                }
                throw new InvalidPinException();
            }
            else if (verifyResult == PasswordVerificationResult.SuccessRehashNeeded)
            {
                user.PinHash = hasher.HashPassword(user.Name, pin);
            }
            loginIpAddress.LastUsedUtc = DateTime.UtcNow;
            user.LastLoginTryUtc = loginIpAddress.LastUsedUtc;
            user.LoginTries += 1;
            loginIpAddress.Failed = 0;
            loginIpAddress.Succeeded += 1;
            Audit(dbContext, user, "AUDIT_LOGIN_PIN_1", loginIpAddress.IpAddress);
            dbContext.SaveChanges();
            var ret = new AuthenticationResponseModel
            {
                Token = GenerateToken(user, opt, false),
                LongLivedToken = GenerateLongLivedToken(user, opt),
                RequiresPass2 = false,
                Username = user.Name
            };
            return ret;
        }

        public void ChangeUserPassword(string authenticationToken, UserPasswordChangeModel userPassswordChange)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Change user password...");
            var hasher = new PasswordHasher<string>();
            var verifyResult = hasher.VerifyHashedPassword(user.Name, user.PasswordHash, userPassswordChange.OldPassword);
            if (verifyResult == PasswordVerificationResult.Failed)
            {
                throw new InvalidOldPasswordException();
            }
            if (userPassswordChange.OldPassword == userPassswordChange.NewPassword)
            {
                throw new PasswordSameAsOldException();
            }
            if (!VerifyPasswordStrength(userPassswordChange.NewPassword))
            {
                throw new ChangedPasswordNotStrongEnoughException();
            }
            user.PasswordHash = hasher.HashPassword(user.Name, userPassswordChange.NewPassword);
            user.LogoutUtc = DateTime.UtcNow;
            var dbContext = GetDbContext();
            Audit(dbContext, user, "AUDIT_PASSWORD_CHANGED");
            dbContext.SaveChanges();
        }

        public bool Logout(string authenticationToken)
        {
            logger.LogDebug("Logout user...");
            var opt = GetOptions();
            if (ValidateToken(authenticationToken, opt, false))
            {
                var tokenHandler = new JwtSecurityTokenHandler();
                var securityToken = tokenHandler.ReadToken(authenticationToken) as JwtSecurityToken;
                var claim = securityToken.Claims.FirstOrDefault(claim => claim.Type == "unique_name");
                if (claim != null)
                {
                    var dbContext = GetDbContext();
                    var loginName = claim.Value.ToLowerInvariant();
                    var user = dbContext.DbUsers.SingleOrDefault(u => u.LoginName == loginName);
                    if (user != null && HasCurrentSessionVersion(securityToken, user) && !(user.LogoutUtc > securityToken.IssuedAt))
                    {
                        user.LogoutUtc = DateTime.UtcNow;
                        Audit(dbContext, user, "AUDIT_LOGOUT");
                        dbContext.SaveChanges();
                        return true;
                    }
                }
            }
            return false;
        }

        // --- password manager

        public void SavePasswordFile(string authenticationToken, string encodedContent)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Save password file...");
            var dbContext = GetDbContext();
            if (user.PasswordFileId == null)
            {
                user.PasswordFile = new DbPasswordFile();
            }
            else
            {
                dbContext.Entry(user).Reference(f => f.PasswordFile).Load();
            }
            user.PasswordFile.Content = encodedContent;
            user.PasswordFile.LastWrittenUtc = DateTime.UtcNow;
            dbContext.SaveChanges();
        }

        public string GetPasswordFile(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Get password file...");
            if (user.PasswordFileId == null)
            {
                throw new PasswordFileNotFoundException();
            }
            var dbContext = GetDbContext();
            dbContext.Entry(user).Reference(f => f.PasswordFile).Load();
            return user.PasswordFile.Content;
        }

        // --- locale

        public string GetLocaleUrl(string locale)
        {
            logger.LogDebug("Get locale url for '{locale}'...", locale);
            var languages = GetOptions().Languages;
            if (languages.Count == 0)
            {
                throw new ArgumentException("No languages configured in appsettings.json.");
            }
            var language = locale.ToLowerInvariant();
            var idx = language.IndexOf("-");
            if (idx >= 0)
            {
                language = language.Substring(0, idx);
            }
            if (!languages.Contains(language))
            {
                language = languages[0];
            }
            string cacheKey = $"locale-{language}";
            if (memoryCache.TryGetValue(cacheKey, out string cachedUrl))
            {
                logger.LogDebug("Locale url returned from memory cache.");
                return cachedUrl;
            }
            var filename = $"wwwroot/locale/{language}.json";
            if (!File.Exists(filename))
            {
                throw new ArgumentException($"Language file '{filename}' not found.");
            }
            using var sha256 = SHA256.Create();
            using var stream = File.OpenRead(filename);
            var hash = sha256.ComputeHash(stream);
            var v = BitConverter.ToString(hash).Replace("-", "");
            string url = $"/locale/{language}.json?v={v}";
            var options = new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(TimeSpan.FromHours(24))
                .SetSlidingExpiration(TimeSpan.FromHours(1));
            memoryCache.Set(cacheKey, url, options);
            logger.LogDebug("Locale url added to memory cache.");
            return url;
        }

        // --- slideshow

        public SlideShowModel GetSlideShow(string authenticationToken)
        {
            logger.LogDebug("Get slideshow...");
            var opt = GetOptions();
            var model = new SlideShowModel { Interval = 10, Pictures = new List<SlideShowPictureModel>() };
            try
            {
                if (!string.IsNullOrEmpty(authenticationToken) && authenticationToken != "undefined")
                {
                    var user = GetUserFromToken(authenticationToken);
                    if (HasRole(user, "family"))
                    {
                        if (!string.IsNullOrEmpty(opt.SlideShowFamilyPhotos) && File.Exists(opt.SlideShowFamilyPhotos))
                        {
                            var familyModel = JsonSerializer.Deserialize<SlideShowModel>(File.ReadAllText(opt.SlideShowFamilyPhotos, Encoding.UTF8));
                            model.Interval = familyModel.Interval;
                            foreach (var pic in familyModel.Pictures)
                            {
                                model.Pictures.Add(pic);
                            }
                        }
                    }
                }
            }
            catch
            {
                logger.LogDebug("Invalid token.");
            }
            if (!string.IsNullOrEmpty(opt.SlideShowPublicPhotos) && File.Exists(opt.SlideShowPublicPhotos))
            {
                var publicModel = JsonSerializer.Deserialize<SlideShowModel>(File.ReadAllText(opt.SlideShowPublicPhotos, Encoding.UTF8));
                model.Interval = publicModel.Interval;
                foreach (var pic in publicModel.Pictures)
                {
                    model.Pictures.Add(pic);
                }
            }
            return model;
        }

        // --- photo frame URLs

        public List<string> GetPhotoFrameUrls(string authenticationToken)
        {
            logger.LogDebug("Get photo frame URLs...");
            List<string> urls = new();
            var opt = GetOptions();
            try
            {
                if (!string.IsNullOrEmpty(authenticationToken) && authenticationToken != "undefined")
                {
                    bool isFamily = authenticationToken == opt.FamilyAccessToken;
                    if (!isFamily)
                    {
                        var user = GetUserFromToken(authenticationToken);
                        isFamily = HasRole(user, "family");
                    }
                    if (isFamily)
                    {
                        if (!string.IsNullOrEmpty(opt.PhotoFrameFamilyUrls) && File.Exists(opt.PhotoFrameFamilyUrls))
                        {
                            var familyUrls = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(opt.PhotoFrameFamilyUrls, Encoding.UTF8));
                            if (familyUrls != null)
                            {
                                urls.AddRange(familyUrls);
                            }
                        }
                    }
                }
            }
            catch
            {
                logger.LogDebug("Invalid token.");
            }
            if (!string.IsNullOrEmpty(opt.PhotoFramePublicUrls) && File.Exists(opt.PhotoFramePublicUrls))
            {
                var publicUrls = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(opt.PhotoFramePublicUrls, Encoding.UTF8));
                if (publicUrls != null)
                {
                    urls.AddRange(publicUrls);
                }
            }
            return urls;
        }

        public string GetFamilyAccessToken(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Get family access token...");
            if (HasRole(user, "family"))
            {
                var opt = GetOptions();
                return opt.FamilyAccessToken;
            }
            return null;
        }

        // --- markdown

        public string GetMarkdown(string authenticationToken, string host, string id, string locale)
        {
            logger.LogDebug("Get markdown for id '{id}' and locale '{locale}'...", id, locale);
            var opt = GetOptions();
            if (id == "startpage")
            {
                id = GetStartPage(host);
            }
            if (int.TryParse(id, out int documentId))
            {
                return GetMarkdownByDocumentId(authenticationToken, documentId, locale);
            }
            var contentConfig = GetContentById(id, locale, opt.Markdown);
            if (contentConfig != null)
            {
                if (int.TryParse(contentConfig.Content, out int docId))
                {
                    return GetMarkdownByDocumentId(authenticationToken, docId, locale);
                }
                if (contentConfig.Content != null && File.Exists(contentConfig.Content))
                {
                    var render = string.IsNullOrEmpty(contentConfig.Role);
                    if (!render && !string.IsNullOrEmpty(authenticationToken))
                    {
                        try
                        {
                            render = HasRole(GetUserFromToken(authenticationToken), contentConfig.Role);
                        }
                        catch
                        {
                        }
                    }
                    if (render)
                    {
                        var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
                        var markdown = Markdown.ToHtml(File.ReadAllText(contentConfig.Content), pipeline);
                        return markdown;
                    }
                }
            }
            return $"<p>{GetAccessDeniedMessage(locale)}.</p>";
        }

        // --- data deletion

        public bool ExecuteConfirmedDataDeletion(string authenticationToken, string password, string ipAddress, Func<bool> delete)
        {
            var user = VerifyPasskeyPassword(authenticationToken, password, ipAddress);
            var dbContext = GetDbContext();
            using var transaction = dbContext.Database.BeginTransaction();
            var locked = dbContext.DbUsers.Where(u => u.Id == user.Id && u.LoginEnabled &&
                    u.SessionVersion == user.SessionVersion && u.LogoutUtc == user.LogoutUtc && u.PasswordHash == user.PasswordHash)
                .ExecuteUpdate(setters => setters.SetProperty(u => u.SessionVersion, u => u.SessionVersion));
            if (locked != 1) throw new AccountSecurityConflictException();
            var result = delete();
            transaction.Commit();
            return result;
        }

        public bool DeleteDiary(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Delete diary...");
            var dbContext = GetDbContext();
            var delDiaryEntries = dbContext.DbDiaries.Where(item => item.DbUserId == user.Id);
            if (delDiaryEntries.Any())
            {
                dbContext.DbDiaries.RemoveRange(delDiaryEntries);
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool DeleteDocuments(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Delete documents...");
            var dbContext = GetDbContext();
            var delDocItems = dbContext.DbDocItems.Where(item => item.OwnerId == user.Id && item.Type != DbDocItemType.Contacts);
            if (delDocItems.Any())
            {
                var delDocContents = new List<DbDocContent>();
                foreach (var item in delDocItems)
                {
                    if (item.ContentId.HasValue)
                    {
                        delDocContents.Add(new DbDocContent { Id = item.ContentId.Value });
                    }
                }
                dbContext.DbDocItems.RemoveRange(delDocItems);
                dbContext.DbDocContents.RemoveRange(delDocContents);
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool DeleteNotes(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Delete notes...");
            var dbContext = GetDbContext();
            var delNoteItems = dbContext.DbNotes.Where(item => item.DbUserId == user.Id);
            if (delNoteItems.Any())
            {
                dbContext.DbNotes.RemoveRange(delNoteItems);
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool DeletePasswordFile(string authenticationToken)
        {
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Delete password file...");
            if (user.PasswordFileId != null)
            {
                var dbContext = GetDbContext();
                dbContext.Entry(user).Reference(f => f.PasswordFile).Load();
                dbContext.DbPasswordFiles.Remove(user.PasswordFile);
                dbContext.SaveChanges();
                return true;
            }
            return false;
        }

        public bool DeleteOwnAccount(string authenticationToken, string password, string ipAddress)
        {
            var user = VerifyPasskeyPassword(authenticationToken, password, ipAddress);
            var dbContext = GetDbContext();
            using var transaction = dbContext.Database.BeginTransaction();
            var locked = dbContext.DbUsers.Where(u => u.Id == user.Id && u.LoginEnabled &&
                    u.SessionVersion == user.SessionVersion && u.LogoutUtc == user.LogoutUtc && u.PasswordHash == user.PasswordHash)
                .ExecuteUpdate(setters => setters.SetProperty(u => u.SessionVersion, u => u.SessionVersion));
            if (locked != 1) throw new AccountSecurityConflictException();
            DeleteUserData(dbContext, user);
            transaction.Commit();
            return true;
        }

        public bool DeleteUser(string authenticationToken, string username)
        {
            var administrator = GetUserFromToken(authenticationToken);
            logger.LogDebug("Delete username '{username}'...", username);
            if (!HasRole(administrator, "usermanager") || administrator.LoginName == username.ToLowerInvariant())
                throw new AccessDeniedPermissionException();
            var dbContext = GetDbContext();
            var loginName = username.ToLowerInvariant();
            var user = dbContext.DbUsers.SingleOrDefault(u => u.LoginName == loginName)
                ?? throw new InvalidUsernameException();
            DeleteUserData(dbContext, user);
            return true;
        }

        private static void DeleteUserData(DbMynaContext dbContext, DbUser user)
        {
            var usermanagerRole = dbContext.DbRoles.SingleOrDefault((r) => r.DbUserId == user.Id && r.Name == "usermanager");
            if (usermanagerRole != null)
            {
                var cntUserManagers = dbContext.DbRoles.Count((r) => r.Name == "usermanager");
                if (cntUserManagers == 1)
                {
                    throw new UserManagerRequiredException();
                }
            }
            if (user.PasswordFileId.HasValue)
            {
                var delpwdfile = new DbPasswordFile { Id = user.PasswordFileId.Value };
                dbContext.DbPasswordFiles.Attach(delpwdfile);
                dbContext.DbPasswordFiles.Remove(delpwdfile);
            }
            var regs = dbContext.DbRegistrations
                .Where(r => r.ConfirmedById == user.Id || r.Email == user.Email);
            dbContext.DbRegistrations.RemoveRange(regs);
            var delResetPasswords = dbContext.DbResetPasswords.Where(r => r.Email == user.Email);
            dbContext.DbResetPasswords.RemoveRange(delResetPasswords);
            var delDocItems = dbContext.DbDocItems.Where(item => item.OwnerId == user.Id);
            var delDocContents = new List<DbDocContent>();
            foreach (var item in delDocItems)
            {
                if (item.ContentId.HasValue)
                {
                    delDocContents.Add(new DbDocContent { Id = item.ContentId.Value });
                }
            }
            dbContext.DbDocItems.RemoveRange(delDocItems);
            dbContext.DbDocContents.RemoveRange(delDocContents);
            dbContext.DbUsers.Remove(user);
            dbContext.SaveChanges();
        }

        // --- audit

        public List<AuditModel> GetAudit(string authenticationToken, int maxResults, DateTime? beforeUtc)
        {
            var ret = new List<AuditModel>();
            var user = GetUserFromToken(authenticationToken);
            logger.LogDebug("Get {maxResults} audit items before {beforeUtc}...", maxResults, beforeUtc);
            var dbContext = GetDbContext();
            System.Linq.Expressions.Expression<Func<DbAudit, bool>> where;
            if (!beforeUtc.HasValue)
            {
                where = a => a.DbUserId == user.Id;
            }
            else
            {
                where = a => a.DbUserId == user.Id && a.PerformedUtc < beforeUtc;
            }
            var auditItems = dbContext.DbAuditItems
                .Where(where)
                .OrderByDescending(a => a.PerformedUtc)
                .ThenByDescending(a => a.Id)
                .Take(maxResults);
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug("Audit query SQL: {sql}", auditItems.ToQueryString());
            }
            foreach (var auditItem in auditItems)
            {
                ret.Add(new AuditModel { PerformedUtc = auditItem.PerformedUtc, Action = auditItem.Action });
            }
            return ret;
        }

        // --- database access

        public DbMynaContext GetDbContext()
        {
            return dbPostgresContext;
        }

        // --- private

        private static (byte[] Data, string ContentType) TransformPhoto(byte[] imageBytes, bool saveAsPng)
        {
            using var data = SKData.CreateCopy(imageBytes);
            using var codec = SKCodec.Create(data);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                (long)codec.Info.Width * codec.Info.Height > 40_000_000)
            {
                throw new InvalidProfilePhotoException();
            }
            var sourceInfo = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var source = new SKBitmap(sourceInfo);
            if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success)
            {
                throw new InvalidProfilePhotoException();
            }
            var cropSize = Math.Min(source.Width, source.Height);
            var sourceRect = new SKRect(
                (source.Width - cropSize) / 2f,
                (source.Height - cropSize) / 2f,
                (source.Width + cropSize) / 2f,
                (source.Height + cropSize) / 2f);
            using var result = new SKBitmap(new SKImageInfo(90, 90, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(result))
            {
                canvas.DrawBitmap(
                    source,
                    sourceRect,
                    new SKRect(0, 0, 90, 90),
                    new SKSamplingOptions(SKCubicResampler.CatmullRom));
            }
            using var image = SKImage.FromBitmap(result);
            using var encoded = image.Encode(saveAsPng ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 75);
            if (encoded == null)
            {
                throw new InvalidProfilePhotoException();
            }
            return (encoded.ToArray(), saveAsPng ? "image/png" : "image/jpeg");
        }

        private static string GetPhotoContentUrl(Guid photoId, long userId, DateTime updatedUtc)
        {
            var version = new DateTimeOffset(updatedUtc).ToUnixTimeSeconds();
            return $"/api/pwdman/photo/content?photoId={photoId:D}&userId={userId}&v={version}";
        }

        private static bool TryGetPhotoContentId(string photoUrl, out Guid photoId)
        {
            photoId = Guid.Empty;
            if (string.IsNullOrEmpty(photoUrl))
            {
                return false;
            }
            const string key = "photoId=";
            var keyStart = photoUrl.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (keyStart < 0)
            {
                return false;
            }
            keyStart += key.Length;
            var keyEnd = photoUrl.IndexOf('&', keyStart);
            var value = keyEnd >= 0 ? photoUrl.Substring(keyStart, keyEnd - keyStart) : photoUrl.Substring(keyStart);
            return Guid.TryParse(value, out photoId);
        }

        private static bool IsLegacyPhotoPath(string photoUrl)
        {
            return !string.IsNullOrWhiteSpace(photoUrl) && !TryGetPhotoContentId(photoUrl, out _);
        }

        private static bool TryResolveLegacyPhotoFilePath(string photoUrl, out string photoPath)
        {
            photoPath = $"wwwroot/{photoUrl}";
            return File.Exists(photoPath);
        }

        private static DownloadResult CreatePhotoDownloadResult(byte[] data, string contentType)
        {
            return new DownloadResult
            {
                Stream = new MemoryStream(data),
                FileName = GetPhotoFileName(contentType),
                ContentType = contentType
            };
        }

        private static string GetPhotoFileName(string contentType)
        {
            return string.Equals(contentType, "image/png", StringComparison.OrdinalIgnoreCase) ? "profile-photo.png" : "profile-photo.jpg";
        }

        private sealed class CachedPhotoContent
        {
            public byte[] Data { get; set; }

            public string ContentType { get; set; }
        }

        private string GetMarkdownByDocumentId(string authenticationToken, int docItemId, string locale)
        {
            string cacheKey = $"markdown-{docItemId}";
            if (memoryCache.TryGetValue(cacheKey, out string cachedMarkdown))
            {
                logger.LogDebug("Markdown returned from memory cache.");
                return cachedMarkdown;
            }
            var dbContext = GetDbContext();
            var docItem = dbContext.DbDocItems.SingleOrDefault(item => item.Type == DbDocItemType.Item && item.Id == docItemId);
            if (docItem != null && docItem.ContentId.HasValue)
            {
                var render = AccessRole.IsEverbody(docItem.AccessRole);
                if (!render &&
                    !string.IsNullOrEmpty(authenticationToken) &&
                    !AccessRole.IsOwner(docItem.AccessRole))
                {
                    try
                    {
                        render = HasRole(GetUserFromToken(authenticationToken), docItem.AccessRole);
                    }
                    catch
                    {
                    }
                }
                if (render)
                {
                    var docContent = dbContext.DbDocContents.SingleOrDefault(c => c.Id == docItem.ContentId.Value);
                    if (docContent != null)
                    {
                        var content = Encoding.UTF8.GetString(docContent.Data);
                        var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
                        var markdown = Markdown.ToHtml(content, pipeline);
                        if (AccessRole.IsEverbody(docItem.AccessRole))
                        {
                            var options = new MemoryCacheEntryOptions()
                                .SetAbsoluteExpiration(TimeSpan.FromHours(24))
                                .SetSlidingExpiration(TimeSpan.FromHours(1));
                            memoryCache.Set(cacheKey, markdown, options);
                            logger.LogDebug("Markdown added to memory cache.");
                        }
                        return markdown;
                    }
                }
            }
            return $"<p>{GetAccessDeniedMessage(locale)}.</p>";
        }

        private static string GetAccessDeniedMessage(string locale)
        {
            return locale != null && locale.StartsWith("de-") ? "Zugriff verweigert" : "Access denied";
        }

        private DbUser GetDbUserByName(string username)
        {
            var loginName = username.ToLowerInvariant();
            var dbContext = GetDbContext();
            DbUser ret = null;
            if (loginName.Contains('@'))
            {
                // login by email address restricted
                var user = dbContext.DbUsers.SingleOrDefault(u => u.Email == loginName);
                if (user != null && user.AllowResetPassword)
                {
                    ret = user;
                }
            }
            else
            {
                ret = dbContext.DbUsers.SingleOrDefault(u => u.LoginName == loginName);
            }
            return ret;
        }

        private bool ValidateToken(string token, PwdManOptions opt, bool useLongLived = false)
        {
            var signKey = useLongLived ? opt.TokenConfig.LongLivedSignKey : opt.TokenConfig.SignKey;
            var securityKey = GetSymmetricSecurityKey(signKey);
            var tokenHandler = new JwtSecurityTokenHandler();
            try
            {
                var vaildateParams = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidIssuer = opt.TokenConfig.Issuer,
                    ValidAudience = opt.TokenConfig.Audience,
                    IssuerSigningKey = securityKey,
                    ClockSkew = TimeSpan.FromMinutes(1) // 1 minute tolerance for the expiration date
                };
                tokenHandler.ValidateToken(token, vaildateParams, out SecurityToken validatedToken);
            }
            catch
            {
                logger.LogDebug("Invalid token specified.");
                return false;
            }
            return true;
        }

        private DbLoginIpAddress CheckLoginIpAddress(DbMynaContext dbContext, DbUser user, string ipAddress, PwdManOptions opt)
        {
            var loginIpAddress = dbContext.DbLoginIpAddresses
                .SingleOrDefault(ip => ip.DbUserId == user.Id && ip.IpAddress == ipAddress);
            if (loginIpAddress != null && loginIpAddress.Failed >= opt.MaxLoginTryCount)
            {
                var sec = (DateTime.UtcNow - loginIpAddress.LastUsedUtc).TotalSeconds;
                if (sec < opt.AccountLockTime)
                {
                    logger.LogDebug("Account disabled. Too many login tries.");
                    throw new AccountLockedException((opt.AccountLockTime - (int)sec) / 60 + 1);
                }
                loginIpAddress.Failed = 0;
            }
            if (loginIpAddress == null)
            {
                CleanupLoginIpAddress(dbContext, user.Id);
                loginIpAddress = new DbLoginIpAddress { DbUserId = user.Id, IpAddress = ipAddress };
                dbContext.DbLoginIpAddresses.Add(loginIpAddress);
            }
            loginIpAddress.LastUsedUtc = DateTime.UtcNow;
            return loginIpAddress;
        }

        private static ContentConfig GetContentById(string id, string locale, List<ContentConfig> contents)
        {
            string language = null;
            if (locale != null)
            {
                var arr = locale.Split('-');
                if (arr.Length > 0)
                {
                    language = arr[0].ToLower();
                }
            }
            var contentConfig = contents.Find((c) => c.Id == id);
            if (contentConfig == null)
            {
                return null;
            }
            var content = contentConfig.Content;
            var role = contentConfig.Role;
            if (contentConfig.Languages?.Count > 0)
            {
                foreach (var c in contentConfig.Languages)
                {
                    if (string.IsNullOrEmpty(c.Language))
                    {
                        content = c.Content; // default
                    }
                    else if (c.Language == language)
                    {
                        content = c.Content;
                        break;
                    }
                }
            }
            return new ContentConfig { Id = id, Content = content, Role = role };
        }

        private static EmailTemplateConfig GetEmailTemplateConfig(string contentId, PwdManOptions opt, string locale = null)
        {
            if (!string.IsNullOrEmpty(opt.EmailServiceConfig.SenderAddress))
            {
                ContentConfig contentConfig = GetContentById(contentId, locale, opt.EmailServiceConfig.Templates);
                if (!string.IsNullOrEmpty(contentConfig?.Content))
                {
                    string json = File.ReadAllText(contentConfig.Content);
                    return JsonSerializer.Deserialize<EmailTemplateConfig>(json);
                }
            }
            return null;
        }

        private async Task SendEmail(string subject, string recipient, string plainText, PwdManOptions opt)
        {
            EmailClient emailClient = new(opt.EmailServiceConfig.ConnectionString);
            EmailContent emailContent = new(subject)
            {
                PlainText = plainText
            };
            EmailMessage emailMessage = new(opt.EmailServiceConfig.SenderAddress, recipient, emailContent);
            try
            {
                _ = await emailClient.SendAsync(WaitUntil.Started, emailMessage);
            }
            catch (Exception ex)
            {
                logger.LogError("Failed to send email '{subject}' to {recipient}: {msg}.", subject, recipient, ex.Message);
            }
        }

        private async Task SendSecurityWarningEmailAsync(DbUser user, string ipAddress, PwdManOptions opt, string locale)
        {
            EmailTemplateConfig securityConfig = GetEmailTemplateConfig("TemplateIdSecurityWarning", opt, locale);
            if (securityConfig != null)
            {
                DateTime now = DateTime.UtcNow;
                CultureInfo ci = CultureInfo.CreateSpecificCulture(locale);
                string plainText = securityConfig.PlainText
                    .Replace("{{Name}}", user.Name)
                    .Replace("{{Date}}", now.ToString("d", ci))
                    .Replace("{{Time}}", $"{now.ToString("T", ci)} UTC")
                    .Replace("{{IPAddress}}", ipAddress);
                await SendEmail(securityConfig.Subject, user.Email, plainText, opt);
            }
        }

        private async Task SendResetPasswordEmailAsync(DbUser user, string code, string email, PwdManOptions opt, string locale)
        {
            EmailTemplateConfig resetPasswordConfig = GetEmailTemplateConfig("TemplateIdResetPassword", opt, locale);
            if (resetPasswordConfig != null)
            {
                string plainText = resetPasswordConfig.PlainText
                    .Replace("{{Name}}", user.Name)
                    .Replace("{{Code}}", code)
                    .Replace("{{Valid}}", opt.ResetPasswordTokenExpireMinutes.ToString());
                await SendEmail(resetPasswordConfig.Subject, email, plainText, opt);
            }
        }

        private async Task SendRegistrationRequestEmailAsync(string email, PwdManOptions opt)
        {
            EmailTemplateConfig registrationConfig = GetEmailTemplateConfig("TemplateIdRegistrationRequest", opt);
            if (registrationConfig != null)
            {
                string plainText = registrationConfig.PlainText.Replace("{{Email}}", email);
                await SendEmail(registrationConfig.Subject, opt.EmailServiceConfig.AdminRecipientAddress, plainText, opt);
            }
        }

        private async Task SendConfirmationRegistrationEmailAsync(DbRegistration registration, bool reject, string email, PwdManOptions opt, string locale)
        {
            if (reject)
            {
                EmailTemplateConfig deniedConfig = GetEmailTemplateConfig("TemplateIdRegistrationDenied", opt, locale);
                if (deniedConfig != null)
                {
                    await SendEmail(deniedConfig.Subject, email, deniedConfig.PlainText, opt);
                }
            }
            else
            {
                EmailTemplateConfig successConfig = GetEmailTemplateConfig("TemplateIdRegistrationSuccess", opt, locale);
                if (successConfig != null)
                {
                    string plainText = successConfig.PlainText.Replace("{{Code}}", registration.Token);
                    await SendEmail(successConfig.Subject, email, plainText, opt);
                }
            }
        }

        private PwdManOptions GetOptions()
        {
            var opt = Configuration.GetSection("PwdMan").Get<PwdManOptions>();
            opt ??= new PwdManOptions();
            opt.TokenConfig ??= new TokenConfig();
            opt.EmailServiceConfig ??= new EmailServiceConfig();
            opt.FriendlyCaptchaConfig ??= new FriendlyCaptchaConfig();
            var signKey = Environment.GetEnvironmentVariable("PWDMAN_TOKEN_SIGNKEY");
            if (!string.IsNullOrWhiteSpace(signKey))
            {
                opt.TokenConfig.SignKey = signKey;
            }
            var longLivedSignKey = Environment.GetEnvironmentVariable("PWDMAN_TOKEN_LONGLIVEDSIGNKEY");
            if (!string.IsNullOrWhiteSpace(longLivedSignKey))
            {
                opt.TokenConfig.LongLivedSignKey = longLivedSignKey;
            }
            var friendlyCaptchaApiKey = Environment.GetEnvironmentVariable("PWDMAN_FRIENDLYCAPTCHA_APIKEY");
            if (!string.IsNullOrWhiteSpace(friendlyCaptchaApiKey))
            {
                opt.FriendlyCaptchaConfig.APIKey = friendlyCaptchaApiKey;
            }
            var emailConnectionString = Environment.GetEnvironmentVariable("PWDMAN_EMAILSERVICE_CONNECTIONSTRING");
            if (!string.IsNullOrWhiteSpace(emailConnectionString))
            {
                opt.EmailServiceConfig.ConnectionString = emailConnectionString;
            }
            var familyAccessToken = Environment.GetEnvironmentVariable("PWDMAN_FAMILYACCESSTOKEN");
            if (!string.IsNullOrWhiteSpace(familyAccessToken))
            {
                opt.FamilyAccessToken = familyAccessToken;
            }
            return opt;
        }

        private string GetValidLocale(string locale, DbMynaContext dbContext = null, string email = null)
        {
            if (locale == null && dbContext != null)
            {
                var registration = dbContext.DbRegistrations.SingleOrDefault((r) => r.Email == email);
                locale = registration?.Locale;
            }
            if (locale != null)
            {
                try
                {
                    CultureInfo.CreateSpecificCulture(locale);
                }
                catch
                {
                    locale = null;
                }
            }
            if (locale == null)
            {
                var languages = GetOptions().Languages;
                if (languages.Count == 0)
                {
                    throw new ArgumentException("No languages configured in appsettings.json.");
                }
                locale = CultureInfo.CreateSpecificCulture(languages[0]).IetfLanguageTag;
            }
            return locale;
        }

        private string GetStartPage(string host)
        {
            string startPage = GetOptions().StartPage;
            if (host != null && GetOptions().StartPagePerHost != null)
            {
                foreach (var cfg in GetOptions().StartPagePerHost)
                {
                    if (host.Contains(cfg.Host, StringComparison.OrdinalIgnoreCase))
                    {
                        startPage = cfg.StartPage;
                        break;
                    }
                }
            }
            return startPage;
        }

        private async Task ValidateCaptchaAsync(string captcha, FriendlyCaptchaConfig config)
        {
            if (string.IsNullOrEmpty(config.APIKey) || string.IsNullOrEmpty(config.SiteKey) || string.IsNullOrEmpty(config.VerifyURI))
            {
                logger.LogDebug("Friendly captcha is not configured.");
                return;
            }
            HttpClient client = new();
            CaptchaValidationPayload payload = new()
            {
                Response = captcha,
                Sitekey = config.SiteKey
            };
            client.DefaultRequestHeaders.Add("X-API-Key", config.APIKey);
            try
            {
                HttpResponseMessage response = await client.PostAsJsonAsync(config.VerifyURI, payload);
                response.EnsureSuccessStatusCode();
                CaptchaValidationResponse captchaResponse = await response.Content.ReadFromJsonAsync<CaptchaValidationResponse>();
                if (!captchaResponse.Success)
                {
                    throw new AccessDeniedPermissionException();
                }
            }
            catch (HttpRequestException ex)
            {
                // ignore failures if captcha server is not reachable
                logger.LogWarning("Failed to verify captcha: {msg}", ex.Message);
            }
        }

        private class CaptchaValidationPayload
        {
            [JsonPropertyName("response")]
            public string Response { get; set; }
            [JsonPropertyName("sitekey")]
            public string Sitekey { get; set; }
        }

        private class CaptchaValidationResponse
        {
            [JsonPropertyName("success")]
            public bool Success { get; set; }
        }

        // --- private static

        private static (string AuditParam, bool SendWarning) TrackLoginClient(DbMynaContext dbContext, DbUser user, string clientUuid, string clientName, string ipAddress)
        {
            var auditParam = ipAddress;
            var sendWarning = true;
            if (!string.IsNullOrEmpty(clientUuid))
            {
                sendWarning = false;
                var client = dbContext.DbUserClients.SingleOrDefault(c => c.DbUserId == user.Id && c.ClientUUID == clientUuid);
                if (client == null)
                {
                    sendWarning = dbContext.DbUserClients.Any(c => c.DbUserId == user.Id);
                    client = new DbUserClient { DbUserId = user.Id, ClientUUID = clientUuid, ClientName = clientName };
                    dbContext.DbUserClients.Add(client);
                }
                client.LastLoginIPAddress = ipAddress;
                client.LastLoginUTC = DateTime.UtcNow;
                auditParam += $" [{client.ClientName},{client.ClientUUID}]";
            }
            return (auditParam, sendWarning);
        }

        private static void Audit(DbMynaContext dbContext, DbUser user, string action, params string[] actionParams)
        {
            if (actionParams.Any())
            {
                foreach (var param in actionParams)
                {
                    var p = param.Replace(@"\", @"\\").Replace(":", @"\;");
                    action += $":{p}";
                }
            }
            dbContext.DbAuditItems.Add(new DbAudit { DbUserId = user.Id, PerformedUtc = DateTime.UtcNow, Action = action });
        }

        private static void CleanupLoginIpAddress(DbMynaContext dbContext, long userId)
        {
            var cnt = dbContext.DbLoginIpAddresses.Count(ip => ip.DbUserId == userId);
            if (cnt > 99)
            {
                var cleanup = dbContext.DbLoginIpAddresses.Where(ip => ip.DbUserId == userId).OrderBy(ip => ip.LastUsedUtc).ToList();
                var idx = 0;
                while (cnt > 99 && idx < cleanup.Count)
                {
                    dbContext.DbLoginIpAddresses.Remove(cleanup[idx++]);
                    cnt--;
                }
            }
        }

        private static bool VerifyPasswordStrength(string pwd)
        {
            var pwdGen = new PwdGen();
            if (pwd.Length >= 8)
            {
                var cntSymbols = pwd.Count((c) => pwdGen.Symbols.Contains(c));
                var cntUpper = pwd.Count((c) => pwdGen.UpperCharacters.Contains(c));
                var cntLower = pwd.Count((c) => pwdGen.LowerCharacters.Contains(c));
                var cntDigits = pwd.Count((c) => pwdGen.Digits.Contains(c));
                if (cntSymbols >= 1 && cntUpper >= 1 && cntLower >= 1 && cntDigits >= 1)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasCurrentSessionVersion(JwtSecurityToken token, DbUser user)
        {
            var claim = token.Claims.FirstOrDefault(c => c.Type == "session_version");
            // Tokens issued before session versions were introduced belong to version zero.
            return claim == null ? user.SessionVersion == 0 :
                long.TryParse(claim.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version == user.SessionVersion;
        }

        private static string GenerateToken(DbUser user, PwdManOptions opt, bool requires2FA)
        {
            return GenerateTokenPerType(false, user, opt, requires2FA);
        }

        private static string GenerateLongLivedToken(DbUser user, PwdManOptions opt)
        {
            return GenerateTokenPerType(true, user, opt);
        }

        private static SymmetricSecurityKey GetSymmetricSecurityKey(string signKey)
        {
            // using HmacSha256Signature => 32 bytes key length required since .net 8
            byte[] signKeyBytes = Encoding.ASCII.GetBytes(signKey);
            // see workaround https://github.com/dotnet/aspnetcore/issues/52369#issuecomment-1872286954
            // to avoid invalid JSON web tokens on upgrade
            if (signKeyBytes.Length < 32)
            {
                var newKey = new byte[32]; // zeros by default
                signKeyBytes.CopyTo(newKey, 0);
                return new SymmetricSecurityKey(newKey);
            }
            return new SymmetricSecurityKey(signKeyBytes);
        }

        private static string GenerateTokenPerType(bool useLongLivedToken, DbUser user, PwdManOptions opt, bool requires2FA = false)
        {
            var signKey = useLongLivedToken ? opt.TokenConfig.LongLivedSignKey : opt.TokenConfig.SignKey;
            if (string.IsNullOrEmpty(signKey)) throw new ArgumentException("Token signing key configuration is missing.");
            var tokenDescriptor = new SecurityTokenDescriptor
            {
                NotBefore = DateTime.UtcNow,
                Issuer = opt.TokenConfig.Issuer,
                Audience = opt.TokenConfig.Audience,
                SigningCredentials = new SigningCredentials(GetSymmetricSecurityKey(signKey), SecurityAlgorithms.HmacSha256Signature)
            };
            if (useLongLivedToken)
            {
                tokenDescriptor.Expires = DateTime.UtcNow.AddDays(60);
            }
            else
            {
                tokenDescriptor.Expires = DateTime.UtcNow.AddMinutes(opt.TokenConfig.ExpireMinutes);
            }
            tokenDescriptor.Claims = new Dictionary<string, object>();
            tokenDescriptor.Claims[ClaimTypes.Name] = user.Name;
            tokenDescriptor.Claims["session_version"] = user.SessionVersion;
            if (requires2FA)
            {
                tokenDescriptor.Claims["amr"] = "2fa";
            }
            var tokenHandler = new JwtSecurityTokenHandler();
            var token = tokenHandler.CreateToken(tokenDescriptor);
            return tokenHandler.WriteToken(token);
        }

        private static bool IsValidUsername(string username)
        {
            if (string.IsNullOrEmpty(username))
            {
                return false;
            }
            foreach (var ch in username)
            {
                if (!char.IsLetterOrDigit(ch))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsValidEmailAddress(string email)
        {
            if (string.IsNullOrEmpty(email))
            {
                return false;
            }
            var atidx = email.IndexOf("@");
            if (atidx <= 0 || atidx == email.Length - 1)
            {
                return false;
            }
            var dotIdx = -1;
            var test = email[..atidx] + email[(atidx + 1)..];
            var idx = 0;
            foreach (var ch in test)
            {
                if (ch == '.')
                {
                    dotIdx = idx;
                }
                else if (!char.IsLetterOrDigit(ch) && ch != '-')
                {
                    return false;
                }
                idx++;
            }
            if (dotIdx <= atidx || dotIdx == test.Length - 1)
            {
                return false;
            }
            return true;
        }

        private static string GenerateSecKey()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        }
    }
}
