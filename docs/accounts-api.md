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

A failed username/password sign-in returns the same `ERROR_INVALID_CREDENTIALS` (401) response for an unknown username, incorrect password, disabled login, or active lockout. Passkey assertion failures and disabled or locked accounts return `ERROR_INVALID_PASSKEY_AUTHENTICATION` (401). Password-reset requests return success for valid email syntax whether or not an eligible account exists, and also when throttled; an email is sent only when a reset can be issued. Reset completion uses the same invalid-security-code response for an unknown email, missing or ineligible reset request, lockout, and incorrect code. These neutral responses avoid revealing account state in API errors.

A successful password reset revokes existing login and long-lived tokens, including pending TOTP login tokens, while preserving passkeys and TOTP settings. Log in again using the new password and TOTP if configured, or use an existing passkey. A concurrent account security change can return `ERROR_ACCOUNT_SECURITY_CONFLICT` (409); retry the operation.

The session-version database migration must be applied before using these revocation features. Previously issued tokens remain valid until they expire or the account's sessions are revoked.

## Passkey registration

The portal supports registration, sign-in and management of passkeys for existing accounts, as well as securing an account. Password sign-in remains available. See the [passkey flow guide](passkeys.md) for portal usage and the API workflows.

Configure `PwdMan:Passkeys:RelyingParties` with one entry per relying-party ID. Each entry has a stable `RelyingPartyId` (a domain, without scheme or port), a `RelyingPartyName`, and explicit `Origins` containing the exact HTTPS browser origins for that RP ID. Apply the `AddPasskeyRelyingPartyId` database migration before deploying this version. The API selects the entry using the request's browser `Origin` header and binds that RP ID and origin to the one-time registration or authentication challenge; it never trusts an arbitrary origin. Each origin's hostname must be the RP ID or one of its subdomains. For local development only, `http://localhost` with an optional port is accepted when the RP ID is `localhost`. The origin is the browser page's origin, not necessarily the API server's. Use HTTPS for API requests as well, except for local development. Distinct registrable domains require distinct RP IDs, so users must register a separate passkey for each domain they use. For existing credential rows without a stored RP ID, the first entry in `RelyingParties` is used; keep the RP ID used by those credentials first in the list. Older single-party `RelyingPartyId` configuration remains supported if no relying-party list is configured. Changing an RP ID makes credentials registered under it unusable. Without valid configuration the registration endpoints return `ERROR_PASSKEY_REGISTRATION_UNAVAILABLE` (503), and sign-in endpoints return `ERROR_PASSKEY_AUTHENTICATION_UNAVAILABLE` (503). See `APIServer/appsettings-template.json` for the three-domain example.

1. Sign in normally, including 2FA if enabled. Send `POST /api/pwdman/user/passkeys/registration/options` with the login token in the `token` header and JSON `{ "password": "..." }`. The password is verified again and failed attempts use the existing IP-based lockout. The response has `registrationId` and `publicKey` fields.
2. Convert the base64url-encoded binary members of `publicKey` to byte arrays (or use `PublicKeyCredential.parseCreationOptionsFromJSON` in a supporting browser), and pass the result to `navigator.credentials.create({ publicKey })`. User verification and a discoverable credential are required.
3. Send `POST /api/pwdman/user/passkeys/registration` with the **same** login token and JSON `{ "registrationId": "...", "name": "Optional label", "credential": { ... } }`. The credential must use WebAuthn JSON form: `id`, `rawId`, `type`, `response.attestationObject`, `response.clientDataJSON`, `response.transports` and `clientExtensionResults`, with binary values base64url-encoded. The label is optional and limited to 100 characters. Success returns `{ "id": 123 }` with the new database row ID.

The five-minute challenge is stored in the server process, bound to the account and login token, and consumed once even if verification fails. Restarts invalidate pending registrations. A failed or expired ceremony must start again. Invalid ceremonies return `ERROR_INVALID_PASSKEY_REGISTRATION` (400). Only the credential public key is stored; the authenticator retains the private key.

## Passkey sign-in

1. Send `POST /api/pwdman/auth/passkey/options` without a login token, with the `Content-Type: application/json` header. The response has `authenticationId` and `publicKey` fields. Convert binary fields from base64url (or use `PublicKeyCredential.parseRequestOptionsFromJSON` where available), then call `navigator.credentials.get({ publicKey })`. The server requests a discoverable credential and requires user verification.
2. Send `POST /api/pwdman/auth/passkey?locale={locale}` with JSON `{ "authenticationId": "...", "credential": { ... }, "clientUUID": "...", "clientName": "..." }`. Client fields are optional; UUID is limited to 128 characters and name to 100. The credential uses WebAuthn JSON form: `id`, `rawId`, `type`, `response.authenticatorData`, `response.clientDataJSON`, `response.signature`, `response.userHandle`, and `clientExtensionResults`, with binary values base64url-encoded. A nonempty user handle is required for discoverable sign-in.
3. On success the response contains the normal login `token`, `username`, `requiresPass2: false`, and, if enabled for the account, a `longLivedToken`. The verified passkey replaces the TOTP step for this login; password login still requires TOTP when enabled.

Challenges expire after five minutes, are consumed once even on failure, and are held in server memory. Restarts invalidate them. Each IP can have at most 20 pending challenges, and the server at most 4096; reaching either limit returns `ERROR_PASSKEY_AUTHENTICATION_UNAVAILABLE` (503). Invalid assertions and expired or used challenges return `ERROR_INVALID_PASSKEY_AUTHENTICATION` (401). A successful assertion is still subject to the existing disabled-account and IP lockout checks. Failed assertions do not increment the account's password lockout counter because credential IDs are not secrets and doing so would allow account lockout without possessing a passkey. The server updates the credential counter, backup state and last-use time atomically with login bookkeeping and auditing in a serializable transaction. If a concurrent update causes a serialization failure or deadlock, sign-in returns `ERROR_PASSKEY_AUTHENTICATION_UNAVAILABLE` (503); the client must start a new ceremony.

## Passkey management

All management endpoints require the fully authenticated login token in the `token` header and operate only on that account's credentials. A missing credential or one belonging to another user returns `ERROR_PASSKEY_NOT_FOUND` (404).

| Method | Path | Request and result |
| --- | --- | --- |
| `GET` | `/api/pwdman/user/passkeys` | Returns an array of `{ "id", "name", "relyingPartyId", "createdUtc", "lastUsedUtc", "backupEligible", "backupState" }`; the name, RP ID (for unmapped legacy credentials), and last-used time can be null. The response does not expose credential IDs or public keys. |
| `PUT` | `/api/pwdman/user/passkeys/{id}` | JSON `{ "name": "My device" }`; the name may be null or empty to clear it and is limited to 100 characters. Returns `true`. |
| `DELETE` | `/api/pwdman/user/passkeys/{id}` | JSON `{ "password": "..." }`; confirms the account password with the existing IP-based lockout. Returns `true` and records an audit event. |

Removing the last passkey is allowed: existing password and TOTP login remain available. Deletion prevents future sign-in with that credential, but does not remove it from the authenticator, revoke already-issued login or long-lived tokens, or cancel a separate in-progress registration. Use HTTPS for requests containing passwords except in local development.

## Secure an account

`POST /api/pwdman/user/secure?locale={locale}` requires a fully authenticated login token in the `token` header and JSON `{ "password": "..." }`. Password confirmation uses the existing IP-based lockout. On success it returns `true`, revokes all login and long-lived tokens (including the current token and pending TOTP tokens), removes all passkeys, and records an audit event. Pending registrations cannot complete after the operation, including when completion races with it. Concurrent account security changes can return `ERROR_ACCOUNT_SECURITY_CONFLICT` (409); sign in again and retry if needed.

If the `TemplateIdAccountSecured` email template and email service are configured, a notification is sent; delivery errors are logged and do not roll back the completed operation. The password, TOTP configuration, data-protection key and passkeys stored on authenticators are not changed. For a suspected compromise, change the account password and review other credentials and devices separately.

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
| `POST` | `/api/pwdman/user/{id}/reset-2fa?locale={locale}` | Reset another user's TOTP and revoke their sessions; `usermanager` role required. |
| `GET` | `/api/pwdman/user/audit?max={count}&before={utc}` | Read audit history; `usermanager` role required; `max` defaults to 25 and is limited to 1–1000. |

Before resetting another user's TOTP, the administrator must verify their identity. The endpoint requires a fully authenticated administrator and does not permit self-reset. It returns `true` when TOTP was reset, or `false` when no TOTP configuration existed. The change revokes login, long-lived and pending TOTP tokens and records the administrator's ID in the affected user's audit history. Passwords, passkeys and data-protection keys are unchanged. Concurrent account-security changes can return `ERROR_ACCOUNT_SECURITY_CONFLICT` (409). A configured `TemplateIdAdminTwoFactorReset` notification is sent after the change; if the response is lost, check the account before retrying.

## Password backup and account data

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` / `POST` / `DELETE` | `/api/pwdman/file` | Read, save, or delete the user's encoded password-file payload. |
| `DELETE` | `/api/pwdman/diary` | Delete all the user's diary entries. |
| `DELETE` | `/api/pwdman/documents` | Delete all owned documents and folders, including shared items, but not contacts. |
| `DELETE` | `/api/pwdman/notes` | Delete all the user's notes. |
| `DELETE` | `/api/contacts` | Delete the user's encrypted contacts collection. |
| `DELETE` | `/api/pwdman/user/self` | Delete the authenticated account with JSON `{ "password": "..." }`; the account password is rechecked. |
| `DELETE` | `/api/pwdman/user` | Delete another user by JSON string username; the `usermanager` role is required and self-deletion is not allowed. |
| `GET` | `/api/pwdman/photo?username={username}` | Get a profile-photo reference for a username. |
| `GET` | `/api/pwdman/photo/content?photoId={id}&userId={id}` | Fetch photo bytes by identifier. |

Photo lookup returns a database-backed photo URL, or `null` when no database photo is available or authentication is required but absent. Legacy file URLs are no longer used as a fallback; an invalid supplied token can still produce an authentication error.

Self-deletion requires a fully authenticated token, applies the existing IP-based password lockout, and returns `true` after deletion. The last user manager cannot be deleted (`ERROR_USERMANAGER_REQUIRED`). If the response is lost, the deletion may already have completed; check the account status before retrying. Existing clients that previously used `DELETE /api/pwdman/user` to delete their own account must migrate to the new endpoint.

Each data-category `DELETE` listed above now requires a fully authenticated token and JSON `{ "password": "..." }`. The existing IP-based password lockout applies. The operation returns `true` if data was deleted or `false` if none existed. An account-security race can return `ERROR_ACCOUNT_SECURITY_CONFLICT` (409). If the response is lost, check the category before retrying. Deploy compatible clients together with this API: older clients that delete the final password or contact using the bulk endpoints will otherwise fail. Current clients instead save an empty encrypted collection, which remains present and can trigger an existing-data confirmation on import. These password checks protect the bulk operations, not individual deletions or replacement of encrypted collections; a fully authenticated client can still remove items individually. Appointments are not included.

Additional routes support photo upload/removal, storage usage, account unlock, and password-reset preference. See `PwdManController.cs` for their exact request models. Account and authorization errors are returned as Problem Details with a status code and an `ERROR_*` title. Never log or expose login, long-lived, reset, or appointment access tokens.
