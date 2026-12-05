# Accounts API

Account endpoints are under `/api/pwdman`. Authenticated requests send the login token in the `token` header. Some administrative operations require the `usermanager` role. Registration, login, and password reset are workflows that do not all use an authenticated token; profile photo content is served by a separate endpoint using photo and user identifiers.

## Authentication and account setup

| Method | Path | Purpose |
| --- | --- | --- |
| `POST` | `/api/pwdman/auth?locale={locale}` | Authenticate with a JSON username/password request; may require the second factor. |
| `POST` | `/api/pwdman/auth2` | Complete two-factor authentication using a JSON string code and the pending token in `token`. |
| `GET` | `/api/pwdman/auth/lltoken` | Authenticate a long-lived token; send the token and client UUID (`uuid` header). |
| `POST` | `/api/pwdman/auth/pin` | Unlock with a PIN using the long-lived token in `token`. |
| `GET` | `/api/pwdman/logout` | Revoke/log out the token in `token`. |
| `POST` | `/api/pwdman/register?locale={locale}&captcha={response}` | Request registration; JSON string email body. |
| `POST` | `/api/pwdman/profile` | Complete registration with a JSON `UserRegistrationModel`. |
| `POST` | `/api/pwdman/resetpwd?locale={locale}&captcha={response}` | Request a reset; JSON string email body. |
| `POST` | `/api/pwdman/resetpwd2` | Complete reset with JSON email, reset token, and new password. |
| `POST` | `/api/pwdman/userpwd` | Change password with JSON old/new passwords; requires login token. |

The registration request must be approved before profile creation. Registration and reset requests may require a Friendly Captcha response; see the [Friendly Captcha guide](friendly-captcha.md). The login response supplies the token used by authenticated endpoints. If 2FA is enabled, complete the second-factor step before using account APIs.

## Passkey registration

Passkey registration is available as a server API for existing accounts. Passkey sign-in and the portal UI are not yet implemented; existing password and 2FA login are unchanged.

Configure `PwdMan:Passkeys` with a stable `RelyingPartyId` (a domain, without scheme or port), a `RelyingPartyName`, and an explicit `Origins` array, for example `https://portal.example.com`. Each origin must be HTTPS and use the RP ID or a subdomain of it. For local development only, `http://localhost` with an optional port is also accepted when the RP ID is `localhost`. The origin is the browser page's origin, not necessarily the API server's. Use HTTPS for API requests as well, except for local development. Do not derive these settings from request headers; changing the RP ID later makes existing credentials unusable with the new RP ID. Without valid configuration the registration endpoints return `ERROR_PASSKEY_REGISTRATION_UNAVAILABLE` (503).

1. Sign in normally, including 2FA if enabled. Send `POST /api/pwdman/user/passkeys/registration/options` with the login token in the `token` header and JSON `{ "password": "..." }`. The password is verified again and failed attempts use the existing IP-based lockout. The response has `registrationId` and `publicKey` fields.
2. Convert the base64url-encoded binary members of `publicKey` to byte arrays (or use `PublicKeyCredential.parseCreationOptionsFromJSON` in a supporting browser), and pass the result to `navigator.credentials.create({ publicKey })`. User verification and a discoverable credential are required.
3. Send `POST /api/pwdman/user/passkeys/registration` with the **same** login token and JSON `{ "registrationId": "...", "name": "Optional label", "credential": { ... } }`. The credential must use WebAuthn JSON form: `id`, `rawId`, `type`, `response.attestationObject`, `response.clientDataJSON`, `response.transports` and `clientExtensionResults`, with binary values base64url-encoded. The label is optional and limited to 100 characters. Success returns `{ "id": 123 }` with the new database row ID.

The five-minute challenge is stored only in this server process, bound to the account and login token, and consumed once even if verification fails. Restarts invalidate pending registrations; deployments with multiple instances need sticky routing or shared atomic challenge storage. A failed or expired ceremony must start again. Invalid ceremonies return `ERROR_INVALID_PASSKEY_REGISTRATION` (400). Only the credential public key is stored; the authenticator retains the private key.

## Profile and administration

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/api/pwdman/user` | Get the signed-in user's profile; `details=true` requests additional details. |
| `PUT` | `/api/pwdman/user/name` | Change the user's display name; JSON string body. |
| `PUT` | `/api/pwdman/user/email` | Change email; JSON string body. |
| `PUT` | `/api/pwdman/user/pin` | Set/clear PIN; JSON string body. |
| `PUT` / `POST` / `DELETE` | `/api/pwdman/user/2fa` | Generate a 2FA key, enable using a JSON string code, or disable. |
| `GET` | `/api/pwdman/users` | List users; `usermanager` role required. |
| `GET` | `/api/pwdman/confirmation` | List pending registrations; `usermanager` role required. |
| `POST` | `/api/pwdman/confirmation` | Approve/reject a registration using a JSON confirmation model; `usermanager` role required. |
| `PUT` | `/api/pwdman/user/role` | Change a user's role; `usermanager` role required. |
| `PUT` | `/api/pwdman/user/{id}/storage` | Change a user's storage quota; `usermanager` role required. |
| `PUT` | `/api/pwdman/user/{id}/loginenabled` | Enable/disable login; `usermanager` role required. |
| `GET` | `/api/pwdman/user/audit?max={count}&before={utc}` | Read audit history; `usermanager` role required; `max` defaults to 25 and is limited to 1–1000. |

## Password backup and account data

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` / `POST` / `DELETE` | `/api/pwdman/file` | Read, save, or delete the user's encoded password-backup payload. |
| `DELETE` | `/api/pwdman/diary` | Delete the user's diary. |
| `DELETE` | `/api/pwdman/documents` | Delete the user's documents. |
| `DELETE` | `/api/pwdman/notes` | Delete the user's notes. |
| `DELETE` | `/api/pwdman/user` | Delete a user by JSON string username; administrative authorization applies. |
| `GET` | `/api/pwdman/photo?username={username}` | Get a profile-photo reference for a username. |
| `GET` | `/api/pwdman/photo/content?photoId={id}&userId={id}` | Fetch photo bytes by identifier. |

Additional routes support photo upload/removal, storage usage, account unlock, and password-reset preference. See `PwdManController.cs` for their exact request models. Account and authorization errors are returned as Problem Details with a status code and an `ERROR_*` title. Never log or expose login, long-lived, reset, or appointment access tokens.
