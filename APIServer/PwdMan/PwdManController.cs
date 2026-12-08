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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using APIServer.PwdMan.Model;
using System.Threading.Tasks;
using System;

namespace APIServer.PwdMan
{
    [ApiController]
    public class PwdManController : ControllerBase
    {
        public IPwdManService PwdManService { get; }

        public PwdManController(IPwdManService pwdManService)
        {
            PwdManService = pwdManService;
        }

        [HttpGet]
        [Route("api/pwdman/photo")]
        public IActionResult GetPhoto([FromQuery] string username)
        {
            if (string.IsNullOrEmpty(username)) throw new MissingParameterException();
            return new JsonResult(PwdManService.GetPhoto(GetToken(), username));
        }

        [HttpGet]
        [Route("api/pwdman/photo/content")]
        public IActionResult GetPhotoContent([FromQuery] string photoId, [FromQuery] long userId)
        {
            if (string.IsNullOrEmpty(photoId)) throw new MissingParameterException();
            if (userId <= 0) throw new MissingParameterException();
            var result = PwdManService.GetPhotoContent(photoId, userId);
            if (result == null)
            {
                return NotFound();
            }
            Response.Headers.CacheControl = "public,max-age=31536000,immutable";
            return File(result.Stream, result.ContentType);
        }

        [HttpPost]
        [Route("api/pwdman/photo")]
        public IActionResult UploadPhoto([FromForm(Name ="photo-file")] IFormFile formFile)
        {
            if (formFile == null) throw new MissingParameterException();
            if (formFile.Length > 10 * 1024 * 1024) throw new FileTooLargeException();
            using var stream = formFile.OpenReadStream();
            return new JsonResult(PwdManService.UploadPhoto(GetToken(), formFile.ContentType, stream));
        }

        [HttpDelete]
        [Route("api/pwdman/photo")]
        public IActionResult DeletePhoto()
        {
            return new JsonResult(PwdManService.DeletePhoto(GetToken()));
        }

        [HttpPost]
        [Route("api/pwdman/resetpwd")]
        public async Task<IActionResult> RequestResetPasswordAsync([FromBody] string email, [FromQuery] string locale, [FromQuery] string captcha)
        {
            if (string.IsNullOrEmpty(email)) throw new MissingParameterException();
            if (email?.Length > Limits.MAX_EMAIL_ADDRESS) throw new InputValueTooLargeException();
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            await PwdManService.RequestResetPasswordAsync(email, ipAddress, locale, captcha);
            return new JsonResult(true);
        }

        [HttpPost]
        [Route("api/pwdman/resetpwd2")]
        public IActionResult ResetPassword([FromBody] UserResetPasswordModel resetPasswordModel)
        {
            if (resetPasswordModel == null ||
                string.IsNullOrEmpty(resetPasswordModel.Password) ||
                string.IsNullOrEmpty(resetPasswordModel.Token) ||
                string.IsNullOrEmpty(resetPasswordModel.Email)) throw new MissingParameterException();
            if (resetPasswordModel?.Password?.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            if (resetPasswordModel?.Token?.Length > Limits.MAX_RESETPWD_CODE) throw new InputValueTooLargeException();
            if (resetPasswordModel?.Email?.Length > Limits.MAX_EMAIL_ADDRESS) throw new InputValueTooLargeException();
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            PwdManService.ResetPassword(resetPasswordModel, ipAddress);
            return new JsonResult(true);
        }

        [HttpPost]
        [Route("api/pwdman/register")]
        public async Task<IActionResult> RequestRegistrationAsync([FromBody] string email, [FromQuery] string locale, [FromQuery] string captcha)
        {
            if (string.IsNullOrEmpty(email)) throw new MissingParameterException();
            if (email?.Length > Limits.MAX_EMAIL_ADDRESS) throw new InputValueTooLargeException();
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            var ret = await PwdManService.RequestRegistrationAsync(email, ipAddress, locale, captcha);
            return new JsonResult(ret);
        }

        [HttpPost]
        [Route("api/pwdman/profile")]
        public IActionResult RegisterUser([FromBody] UserRegistrationModel userRegistration)
        {
            if (userRegistration == null ||
                string.IsNullOrEmpty(userRegistration.Email) ||
                string.IsNullOrEmpty(userRegistration.Username) ||
                string.IsNullOrEmpty(userRegistration.Token) ||
                string.IsNullOrEmpty(userRegistration.Password)) throw new MissingParameterException();
            if (userRegistration?.Email?.Length > Limits.MAX_EMAIL_ADDRESS) throw new InputValueTooLargeException();
            if (userRegistration?.Username?.Length > Limits.MAX_USERNAME) throw new InputValueTooLargeException();
            if (userRegistration?.Token?.Length > Limits.MAX_REGISTER_CODE) throw new InputValueTooLargeException();
            if (userRegistration?.Password?.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.RegisterUser(userRegistration));
        }

        [HttpGet]
        [Route("api/pwdman/confirmation")]
        public IActionResult GetOutstandingRegistrations()
        {
            return new JsonResult(PwdManService.GetOutstandingRegistrations(GetToken()));
        }

        [HttpPost]
        [Route("api/pwdman/confirmation")]
        public async Task<IActionResult> ConfirmRegistrationAsync([FromBody] OutstandingRegistrationModel confirmation)
        {
            if (confirmation == null ||
                string.IsNullOrEmpty(confirmation.Email)) throw new MissingParameterException();
            if (confirmation?.Email?.Length > Limits.MAX_EMAIL_ADDRESS) throw new InputValueTooLargeException();
            var ret = await PwdManService.ConfirmRegistrationAsync(GetToken(), confirmation);
            return new JsonResult(ret);
        }

        [HttpGet]
        [Route("api/pwdman/user")]
        public IActionResult GetUser([FromQuery] bool? details)
        {
            return new JsonResult(PwdManService.GetUser(GetToken(), details.GetValueOrDefault()));
        }

        [HttpGet]
        [Route("api/pwdman/user/{id}/storage")]
        public IActionResult GetUsedStorage(long id)
        {
            return new JsonResult(PwdManService.GetUsedStorage(GetToken(), id));
        }

        [HttpPost]
        [Route("api/pwdman/user/unlock")]
        public IActionResult UnlockUser([FromBody] string username)
        {
            if (string.IsNullOrEmpty(username)) throw new MissingParameterException();
            if (username?.Length > Limits.MAX_USERNAME) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.UnlockUser(GetToken(), username));
        }

        [HttpGet]
        [Route("api/pwdman/user/passkeys")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult GetPasskeys()
        {
            return new JsonResult(PwdManService.GetPasskeys(GetToken()));
        }

        [HttpPut]
        [Route("api/pwdman/user/passkeys/{id:long}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult RenamePasskey(long id, [FromBody] RenamePasskeyModel request)
        {
            if (id <= 0 || request == null || request.Name?.Length > 100) throw new InvalidParameterException();
            PwdManService.RenamePasskey(GetToken(), id, request.Name);
            return new JsonResult(true);
        }

        [HttpDelete]
        [Route("api/pwdman/user/passkeys/{id:long}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult RemovePasskey(long id, [FromBody] RemovePasskeyModel request)
        {
            if (id <= 0) throw new InvalidParameterException();
            if (request == null || string.IsNullOrEmpty(request.Password)) throw new MissingParameterException();
            if (request.Password.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            PwdManService.RemovePasskey(GetToken(), id, request.Password, HttpContext.Connection.RemoteIpAddress.ToString());
            return new JsonResult(true);
        }

        [HttpPost]
        [Route("api/pwdman/user/secure")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> SecureAccount([FromBody] SecureAccountModel request, [FromQuery] string locale)
        {
            if (request == null || string.IsNullOrEmpty(request.Password)) throw new MissingParameterException();
            if (request.Password.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            await PwdManService.SecureAccountAsync(GetToken(), request.Password, HttpContext.Connection.RemoteIpAddress.ToString(), locale, HttpContext.RequestAborted);
            return new JsonResult(true);
        }

        [HttpPost]
        [Route("api/pwdman/user/passkeys/registration/options")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> StartPasskeyRegistrationAsync(
            [FromBody] StartPasskeyRegistrationModel request, [FromServices] PasskeyRegistrationService service)
        {
            if (request == null || string.IsNullOrEmpty(request.Password)) throw new MissingParameterException();
            if (request.Password.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            var result = await service.StartAsync(GetToken(), request.Password, HttpContext.Connection.RemoteIpAddress.ToString(),
                HttpContext.Request.Headers.Origin.ToString(), HttpContext.RequestAborted);
            return new JsonResult(result);
        }

        [HttpPost]
        [Route("api/pwdman/user/passkeys/registration")]
        [RequestSizeLimit(131072)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> CompletePasskeyRegistrationAsync(
            [FromBody] CompletePasskeyRegistrationModel request, [FromServices] PasskeyRegistrationService service)
        {
            if (request == null || string.IsNullOrEmpty(request.RegistrationId) || request.Credential == null) throw new MissingParameterException();
            if (request.RegistrationId.Length != 64 || request.Name?.Length > 100) throw new InvalidParameterException();
            var id = await service.CompleteAsync(GetToken(), request, HttpContext.Request.Headers.Origin.ToString(), HttpContext.RequestAborted);
            return new JsonResult(new { Id = id });
        }

        [HttpPut]
        [Route("api/pwdman/user/2fa")]
        public IActionResult GenerateUser2FAKey([FromBody] bool forceNew)
        {
            return new JsonResult(PwdManService.GenerateUser2FAKey(GetToken(), forceNew));
        }

        [HttpPost]
        [Route("api/pwdman/user/2fa")]
        public IActionResult EnableUser2FA([FromBody]string totp)
        {
            if (string.IsNullOrEmpty(totp)) throw new MissingParameterException();
            return new JsonResult(PwdManService.EnableUser2FA(GetToken(), totp));
        }

        [HttpDelete]
        [Route("api/pwdman/user/2fa")]
        public IActionResult DisableUser2FA()
        {
            return new JsonResult(PwdManService.DisableUser2FA(GetToken()));
        }

        [HttpPut]
        [Route("api/pwdman/user/lltoken")]
        public IActionResult UpdateUserUseLongLivedToken([FromBody] bool useLongLivedToken)
        {
            return new JsonResult(PwdManService.UpdateUserUseLongLivedToken(GetToken(), useLongLivedToken));
        }

        [HttpPut]
        [Route("api/pwdman/user/pin")]
        public IActionResult UpdateUserPin([FromBody] string pin)
        {
            if (pin == null) throw new MissingParameterException();
            if (pin.Length > 0 && (pin.Length < 4 || pin.Length > 6 || !int.TryParse(pin, out _))) throw new InvalidParameterException();
            return new JsonResult(PwdManService.UpdateUserPin(GetToken(), pin));
        }

        [HttpPut]
        [Route("api/pwdman/user/allowresetpwd")]
        public IActionResult UpdateUserAllowResetPassword([FromBody] bool allowResetPassword)
        {
            return new JsonResult(PwdManService.UpdateUserAllowResetPassword(GetToken(), allowResetPassword));
        }

        [HttpPut]
        [Route("api/pwdman/user/name")]
        public IActionResult UpdateUsername([FromBody] string username)
        {
            if (string.IsNullOrEmpty(username)) throw new MissingParameterException();
            if (username?.Length > Limits.MAX_USERNAME) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.UpdateUsername(GetToken(), username));
        }

        [HttpPut]
        [Route("api/pwdman/user/email")]
        public IActionResult UpdateUserEmailAddress([FromBody] string emailAddress)
        {
            if (string.IsNullOrEmpty(emailAddress)) throw new MissingParameterException();
            if (emailAddress?.Length > Limits.MAX_EMAIL_ADDRESS) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.UpdateUserEmailAddress(GetToken(), emailAddress));
        }

        [HttpPut]
        [Route("api/pwdman/user/role")]
        public IActionResult UpdateUserRole([FromBody] UserUpdateRoleModel userUpdateRoleModel)
        {
            if (userUpdateRoleModel == null ||
                string.IsNullOrEmpty(userUpdateRoleModel.Username) ||
                string.IsNullOrEmpty(userUpdateRoleModel.RoleName)) throw new MissingParameterException();
            if (userUpdateRoleModel?.Username?.Length > Limits.MAX_USERNAME) throw new InputValueTooLargeException();
            if (userUpdateRoleModel?.RoleName?.Length > Limits.MAX_ROLE_NAME) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.UpdateUserRole(GetToken(), userUpdateRoleModel));
        }

        [HttpPut]
        [Route("api/pwdman/user/{id}/storage")]
        public IActionResult UpdateStorageQuota(long id, [FromBody] long quota)
        {
            return new JsonResult(PwdManService.UpdateUserStorageQuota(GetToken(), id, quota));
        }

        [HttpPut]
        [Route("api/pwdman/user/{id}/loginenabled")]
        public IActionResult UpdatUserLoginEnabled(long id, [FromBody] bool loginEnabled)
        {
            return new JsonResult(PwdManService.UpdateUserLoginEnabled(GetToken(), id, loginEnabled));
        }

        [HttpPost]
        [Route("api/pwdman/user/{id:long}/reset-2fa")]
        public async Task<IActionResult> ResetUserTwoFactor(long id, [FromQuery] string locale)
        {
            return new JsonResult(await PwdManService.ResetUserTwoFactorAsync(GetToken(), id, locale, HttpContext.RequestAborted));
        }

        [HttpGet]
        [Route("api/pwdman/locale/url/{locale}")]
        public IActionResult GetLocaleUrl(string locale)
        {
            return new JsonResult(PwdManService.GetLocaleUrl(locale));
        }

        [HttpGet]
        [Route("api/pwdman/slideshow")]
        public IActionResult GetSlideShow()
        {
            return new JsonResult(PwdManService.GetSlideShow(GetToken()));
        }

        [HttpGet]
        [Route("api/pwdman/photoframe")]
        public IActionResult GetPhotoFrameUrls()
        {
            return new JsonResult(PwdManService.GetPhotoFrameUrls(GetToken()));
        }

        [HttpGet]
        [Route("api/pwdman/familyaccesstoken")]
        public IActionResult GetFamilyAccessToken()
        {
            return new JsonResult(PwdManService.GetFamilyAccessToken(GetToken()));
        }

        [HttpGet]
        [Route("api/pwdman/markdown/{id}")]
        public IActionResult GetMarkdown(string id, [FromQuery] string locale)
        {
            if (string.IsNullOrEmpty(id)) throw new MissingParameterException();
            return new JsonResult(PwdManService.GetMarkdown(GetToken(), HttpContext.Request.Headers["host"], id, locale));
        }

        [HttpGet]
        [Route("api/pwdman/users")]
        public IActionResult GetUsers()
        {
            return new JsonResult(PwdManService.GetUsers(GetToken()));
        }

        [HttpPost]
        [Route("api/pwdman/auth/passkey/options")]
        [Consumes("application/json")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult StartPasskeyAuthentication()
        {
            return new JsonResult(PwdManService.StartPasskeyAuthentication(HttpContext.Connection.RemoteIpAddress.ToString(),
                HttpContext.Request.Headers.Origin.ToString()));
        }

        [HttpPost]
        [Route("api/pwdman/auth/passkey")]
        [RequestSizeLimit(131072)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> LoginWithPasskey([FromBody] PasskeyAuthenticationModel authentication, [FromQuery] string locale)
        {
            if (authentication == null || string.IsNullOrEmpty(authentication.AuthenticationId) || authentication.Credential == null) throw new MissingParameterException();
            if (authentication.AuthenticationId.Length != 64 || authentication.ClientUUID?.Length > 128 || authentication.ClientName?.Length > 100) throw new InvalidParameterException();
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            return new JsonResult(await PwdManService.AuthenticatePasskeyAsync(authentication, ipAddress,
                HttpContext.Request.Headers.Origin.ToString(), locale, HttpContext.RequestAborted));
        }

        [HttpPost]
        [Route("api/pwdman/auth")]
        public async Task<IActionResult> Login([FromBody] AuthenticationModel authentication, [FromQuery] string locale)
        {
            if (authentication == null ||
                string.IsNullOrEmpty(authentication.Username) ||
                string.IsNullOrEmpty(authentication.Password)) throw new MissingParameterException();
            if (authentication?.Username?.Length > Limits.MAX_USERNAME) throw new InputValueTooLargeException();
            if (authentication?.Password?.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            var ret = await PwdManService.AuthenticateAsync(authentication, ipAddress, locale);
            return new JsonResult(ret);
        }

        [HttpPost]
        [Route("api/pwdman/auth2")]
        public IActionResult LoginPass2([FromBody] string totp)
        {
            if (string.IsNullOrEmpty(totp)) throw new MissingParameterException();
            if (totp?.Length > Limits.MAX_2FA_CODE) throw new InputValueTooLargeException();
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            return new JsonResult(PwdManService.AuthenticateTOTP(GetToken(), totp, ipAddress));
        }

        [HttpGet]
        [Route("api/pwdman/auth/lltoken")]
        public IActionResult LoginWithLongLivedToken()
        {
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            var clientUUID = HttpContext.Request.Headers["uuid"];
            return new JsonResult(PwdManService.AuthenticateLongLivedToken(GetToken(), clientUUID, ipAddress));
        }

        [HttpPost]
        [Route("api/pwdman/auth/pin")]
        public IActionResult LoginPin([FromBody] string pin)
        {
            if (string.IsNullOrEmpty(pin)) throw new MissingParameterException();
            if (pin.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            var ipAddress = HttpContext.Connection.RemoteIpAddress.ToString();
            return new JsonResult(PwdManService.AuthenticatePin(GetToken(), pin, ipAddress));
        }

        [HttpGet]
        [Route("api/pwdman/logout")]
        public IActionResult Logout()
        {
            return new JsonResult(PwdManService.Logout(GetToken()));
        }

        [HttpPost]
        [Route("api/pwdman/userpwd")]
        public IActionResult ChangeUserPassword([FromBody] UserPasswordChangeModel userPasswordChange)
        {
            if (userPasswordChange == null ||
                string.IsNullOrEmpty(userPasswordChange.OldPassword) ||
                string.IsNullOrEmpty(userPasswordChange.NewPassword)) throw new MissingParameterException();
            if (userPasswordChange?.OldPassword?.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            if (userPasswordChange?.NewPassword?.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            PwdManService.ChangeUserPassword(GetToken(), userPasswordChange);
            return new JsonResult(true);
        }

        // --- password manager

        [HttpPost]
        [Route("api/pwdman/file")]
        public IActionResult SavePasswordFile([FromBody] string encodedContent)
        {
            if (string.IsNullOrEmpty(encodedContent)) throw new MissingParameterException();
            if (encodedContent?.Length > Limits.MAX_PWDMAN_CONTENT) throw new InputValueTooLargeException();
            PwdManService.SavePasswordFile(GetToken(), encodedContent);
            return new JsonResult(true);
        }

        [HttpGet]
        [Route("api/pwdman/file")]
        public IActionResult GetPasswordFile()
        {
            return new JsonResult(PwdManService.GetPasswordFile(GetToken()));
        }

        // --- data deletion

        [HttpDelete]
        [Route("api/pwdman/diary")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DeleteDiary([FromBody] SecureAccountModel request)
        {
            return DeleteData(request, () => PwdManService.DeleteDiary(GetToken()));
        }

        [HttpDelete]
        [Route("api/pwdman/documents")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DeleteDocuments([FromBody] SecureAccountModel request)
        {
            return DeleteData(request, () => PwdManService.DeleteDocuments(GetToken()));
        }

        [HttpDelete]
        [Route("api/pwdman/notes")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DeleteNotes([FromBody] SecureAccountModel request)
        {
            return DeleteData(request, () => PwdManService.DeleteNotes(GetToken()));
        }

        [HttpDelete]
        [Route("api/pwdman/file")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DeletePasswordFile([FromBody] SecureAccountModel request)
        {
            return DeleteData(request, () => PwdManService.DeletePasswordFile(GetToken()));
        }

        private IActionResult DeleteData(SecureAccountModel request, System.Func<bool> delete)
        {
            if (request == null || string.IsNullOrEmpty(request.Password)) throw new MissingParameterException();
            if (request.Password.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.ExecuteConfirmedDataDeletion(GetToken(), request.Password, HttpContext.Connection.RemoteIpAddress.ToString(), delete));
        }

        [HttpDelete]
        [Route("api/pwdman/user/self")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DeleteOwnAccount([FromBody] SecureAccountModel request)
        {
            if (request == null || string.IsNullOrEmpty(request.Password)) throw new MissingParameterException();
            if (request.Password.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.DeleteOwnAccount(GetToken(), request.Password, HttpContext.Connection.RemoteIpAddress.ToString()));
        }

        [HttpDelete]
        [Route("api/pwdman/user")]
        public IActionResult DeleteUser([FromBody] string username)
        {
            if (string.IsNullOrEmpty(username)) throw new MissingParameterException();
            if (username?.Length > Limits.MAX_USERNAME) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.DeleteUser(GetToken(), username));
        }

        [HttpGet]
        [Route("api/pwdman/user/audit")]
        public IActionResult GetAudit([FromQuery] int? max, [FromQuery] DateTime? before)
        {
            int maxResults = max ?? 25;
            if (maxResults <= 0 || maxResults > 1000) throw new InvalidParameterException();
            return new JsonResult(PwdManService.GetAudit(GetToken(), maxResults, before));
        }

        // --- private

        private string GetToken()
        {
            return HttpContext.Request.Headers["token"];
        }
    }
}
