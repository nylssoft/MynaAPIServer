# Passkey registration and sign-in

This guide describes how the server's passkey flows work and what a client must do to use them. For the exact request fields and errors, see the [Accounts API](accounts-api.md#passkey-registration).

## Using passkeys in the portal

The portal supports passkey registration, sign-in and management for existing accounts. Open **Account settings > Manage passkeys** to register, list, rename or remove passkeys. Select **Sign in with a passkey** on the login page to sign in without a username. Password sign-in remains available.

For suspected compromise, **Account settings > Secure account** removes all server-side passkeys and revokes all sessions. The portal requires password confirmation and explains the consequences before proceeding.

A passkey does not contain the data-protection key. On a new device, enter the existing key separately to access protected data. The [portal README](https://github.com/nylssoft/TsMynaPortal#what-you-can-do) describes the user-facing steps.

## How a passkey works

A passkey uses a pair of cryptographic keys. The authenticator (for example, a device or password manager) keeps the **private key**. The server stores the corresponding **public key**, which cannot be used to recreate the private key. During sign-in the authenticator signs a fresh challenge, and the server verifies the signature with the public key. The private key is never sent to the server.

The authenticator asks the user to verify their identity, for example with a device PIN, fingerprint, or face recognition. Biometric data is not sent to the server. An authenticator or passkey provider may sync eligible passkeys across the user's devices.

## Before using the APIs

- Configure `PwdMan:Passkeys:RelyingParties` for each portal RP ID with its display name and exact browser origins. The relying-party ID is the portal domain, not the API URL. Different registrable domains require different RP IDs and separately registered passkeys; the server selects the RP by the browser Origin and binds it to the ceremony. See the [configuration details](accounts-api.md#passkey-registration).
- Use HTTPS for the portal and API, except for local development on `localhost`. The origin is the address of the page running in the browser, which can differ from the API address.
- The user must have an existing account. Registration requires a normal login, including TOTP if the account requires it, and confirmation of the account password.
- A client needs WebAuthn support and must convert binary values between browser byte arrays and base64url JSON. Modern browsers may offer `PublicKeyCredential.parseCreationOptionsFromJSON`, `PublicKeyCredential.parseRequestOptionsFromJSON`, and credential `toJSON()` helpers; clients targeting older browsers need equivalent conversion.

## Register a passkey

1. **Start from a signed-in session.** The user signs in normally and chooses to add a passkey. The client asks for the account password again.
2. **Request registration options.** The client sends the password and login token to `POST /api/pwdman/user/passkeys/registration/options`. The server validates the session and password, assigns the account a random stable user handle if it does not already have one, and returns a fresh challenge and registration options. Existing credential IDs are included to help prevent duplicates on the same authenticator.
3. **Create the passkey.** The client passes the options to `navigator.credentials.create({ publicKey })`. The authenticator asks the user to verify themselves and creates a discoverable credential, allowing the user to choose it later without first entering a username.
4. **Complete registration.** The client sends the authenticator's response and the returned `registrationId` to `POST /api/pwdman/user/passkeys/registration`, using the same login token. The server verifies the challenge, origin, relying-party ID, user verification, credential data, and credential ID uniqueness.
5. **Store the public credential.** On success the server saves the public key and related credential metadata and adds an audit entry. The response contains the new row ID; it does not contain the private key.

```text
User / browser                 API server                 Authenticator
	  |  login + password          |                            |
	  |---- registration options ->|                            |
	  |<--- challenge + options ---|                            |
	  |---------------- create credential --------------------->|
	  |<--------------- public credential ----------------------|
	  |---- complete registration->| verify and store public key|
	  |<----------- success -------|                            |
```

Registration challenges are valid for five minutes and tied to the account and login token. The server consumes a challenge when processing completion, including when credential verification fails. Start a new registration if it expires or the attempt fails.

## Sign in with a passkey

1. **Request sign-in options.** The client sends `POST /api/pwdman/auth/passkey/options`, without a login token. The server returns a fresh challenge and options requesting user verification. No username is required.
2. **Ask the authenticator to sign.** The client calls `navigator.credentials.get({ publicKey })`. The user chooses an available passkey and verifies themselves. The authenticator signs the challenge with the private key.
3. **Send the assertion.** The client sends the signed response and `authenticationId` to `POST /api/pwdman/auth/passkey`. The server finds the credential by its ID and checks that the returned user handle belongs to the same account.
4. **Verify and sign in.** The server checks the signature, challenge, origin, relying-party ID, user verification, and signature counter, and checks whether login is enabled and the account is locked for the IP address. On success it updates credential metadata and login records, records an audit event, and returns the normal login token. A long-lived token is also returned if enabled for the account.

```text
User / browser                 API server                 Authenticator
	  |-------- login options ----->|                            |
	  |<--- challenge + options ---|                            |
	  |------------------ get assertion ----------------------->|
	  |<---------------- signed assertion ----------------------|
	  |-------- assertion -------->| verify using public key    |
	  |<--------- login token -----|                            |
```

A successful passkey sign-in with user verification does **not** require a separate TOTP code, even when TOTP is enabled on the account. TOTP remains required for password sign-in when enabled. The server checks the existing IP lockout after a valid assertion; invalid assertions do not increase the password-failure counter.

## Manage passkeys

A signed-in user can list their own passkeys, rename their labels, and remove credentials using the [management APIs](accounts-api.md#passkey-management). Removing a passkey also requires the account password and records an audit event. The last passkey can be removed; password and configured TOTP sign-in remain available.

Removal prevents future sign-in with that credential, but does not delete the copy on the authenticator or revoke sessions that were already issued. A separate registration already in progress is not cancelled by removal.

For a suspected compromise, the [account security API](accounts-api.md#secure-an-account) revokes sessions and removes all registered passkeys, including credentials racing with the operation. It requires a fully authenticated session and the account password. Remove obsolete passkeys from authenticators separately, change the account password, and review other credentials and devices. A normal password reset instead revokes sessions but preserves passkeys and TOTP.

## Operational considerations

- Registration and sign-in challenges expire after five minutes and are kept in the server process. Restarting it invalidates pending attempts.
- A failed sign-in, including a database concurrency conflict, needs a fresh challenge and a new ceremony. The sign-in options endpoint limits pending challenges to 20 per IP and 4096 per server process.
- Changing the relying-party ID makes existing passkeys unusable with the new ID. Localhost and production use separate passkeys.
