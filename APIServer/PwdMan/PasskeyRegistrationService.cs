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
using APIServer.PwdMan.Model;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace APIServer.PwdMan
{
    public class PasskeyRegistrationService(
        IPwdManService pwdManService,
        DbPostgresContext db,
        PasskeyFidoFactory fidoFactory,
        PasskeyRegistrationStore store,
        TimeProvider timeProvider,
        ILogger<PasskeyRegistrationService> logger)
    {
        public async Task<object> StartAsync(string token, string password, string ipAddress, string origin, CancellationToken cancellationToken)
        {
            var party = fidoFactory.Create(origin, true);
            var user = pwdManService.VerifyPasskeyPassword(token, password, ipAddress);
            if (user.PasskeyUserHandle == null)
            {
                var handle = RandomNumberGenerator.GetBytes(32);
                await db.DbUsers.Where(u => u.Id == user.Id && u.PasskeyUserHandle == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.PasskeyUserHandle, handle), cancellationToken);
                await db.Entry(user).ReloadAsync(cancellationToken);
            }
            var existing = await db.DbUserPasskeys.Where(p => p.DbUserId == user.Id)
                .Select(p => p.CredentialId).ToListAsync(cancellationToken);
            var options = party.Fido.RequestNewCredential(new RequestNewCredentialParams
            {
                User = new Fido2User { Id = user.PasskeyUserHandle, Name = user.LoginName, DisplayName = user.Name },
                ExcludeCredentials = existing.Select(id => new PublicKeyCredentialDescriptor(id)).ToList(),
                AuthenticatorSelection = new AuthenticatorSelection
                {
                    ResidentKey = ResidentKeyRequirement.Required,
                    UserVerification = UserVerificationRequirement.Required
                },
                AttestationPreference = AttestationConveyancePreference.None
            });
            var registrationId = store.Add(user.Id, token, options, party.RelyingPartyId, party.Origin);
            using var json = JsonDocument.Parse(options.ToJson());
            return new { RegistrationId = registrationId, PublicKey = json.RootElement.Clone() };
        }

        public async Task<long> CompleteAsync(string token, CompletePasskeyRegistrationModel request, string origin, CancellationToken cancellationToken)
        {
            var user = pwdManService.GetUserFromToken(token);
            var party = fidoFactory.Create(origin, true);
            var challenge = store.Take(request.RegistrationId, user.Id, token, party.Origin);
            if (!string.Equals(challenge.RelyingPartyId, party.RelyingPartyId, StringComparison.OrdinalIgnoreCase) ||
                !user.PasskeyUserHandle.AsSpan().SequenceEqual(challenge.Options.User.Id))
            {
                throw new InvalidPasskeyRegistrationException();
            }
            RegisteredPublicKeyCredential credential;
            try
            {
                credential = await party.Fido.MakeNewCredentialAsync(new MakeNewCredentialParams
                {
                    AttestationResponse = request.Credential,
                    OriginalOptions = challenge.Options,
                    IsCredentialIdUniqueToUserCallback = async (args, ct) =>
                        !await db.DbUserPasskeys.AnyAsync(p => p.CredentialId == args.CredentialId, ct)
                }, cancellationToken);
            }
            catch (Fido2VerificationException ex)
            {
                logger.LogWarning("Passkey registration verification failed: {Error}", ex.Message);
                throw new InvalidPasskeyRegistrationException();
            }
            var passkey = new DbUserPasskey
            {
                DbUserId = user.Id,
                CredentialId = credential.Id,
                PublicKey = credential.PublicKey,
                RelyingPartyId = party.RelyingPartyId,
                SignCount = credential.SignCount,
                BackupEligible = credential.IsBackupEligible,
                BackupState = credential.IsBackedUp,
                Aaguid = credential.AaGuid,
                Transports = credential.Transports == null ? null : JsonSerializer.SerializeToElement(credential.Transports).Deserialize<string[]>(),
                Name = request.Name,
                CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
            };
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Lock the account until the credential is saved, so revocation cannot miss it.
            var updated = await db.DbUsers.Where(u => u.Id == user.Id && u.LoginEnabled &&
                    u.SessionVersion == user.SessionVersion && u.LogoutUtc == user.LogoutUtc && u.PasswordHash == user.PasswordHash)
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.SessionVersion, u => u.SessionVersion), cancellationToken);
            if (updated != 1) throw new InvalidPasskeyRegistrationException();
            db.DbUserPasskeys.Add(passkey);
            db.DbAuditItems.Add(new DbAudit { DbUserId = user.Id, PerformedUtc = timeProvider.GetUtcNow().UtcDateTime, Action = "AUDIT_PASSKEY_REGISTERED" });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_UserPasskeys_CredentialId" })
            {
                logger.LogWarning("Passkey registration rejected because the credential is already registered.");
                throw new InvalidPasskeyRegistrationException();
            }
            return passkey.Id;
        }
    }
}
