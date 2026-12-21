# MynaAPIServer

MynaAPIServer is the backend for [stockfleth.eu](https://www.stockfleth.eu/), a private portal for family and friends. It provides account management, data storage, document sharing, appointment polls, weather forecasts, and game APIs.

The server runs on Windows, macOS, and Linux using ASP.NET Core on .NET 10, Kestrel, and PostgreSQL. The portal, games, slideshow, and photo frame clients are built and hosted separately.

## Client applications

- Portal: [TsMynaPortal](https://github.com/nylssoft/TsMynaPortal)
- Games: [TsSkat](https://github.com/nylssoft/TsSkat), [TsBackgammon](https://github.com/nylssoft/TsBackgammon), [TsChess](https://github.com/nylssoft/TsChess), [TsArkanoid](https://github.com/nylssoft/TsArkanoid), [TsTetrisClassic](https://github.com/nylssoft/TsTetrisClassic), and [TsTetrisArcade](https://github.com/nylssoft/TsTetrisArcade)
- Photos: [TsSlideShow](https://github.com/nylssoft/TsSlideShow) and [TsPhotoFrame](https://github.com/nylssoft/TsPhotoFrame)

## Features

| Area | What the server provides |
| --- | --- |
| **Personal data** | Storage for notes, dated diary entries, contacts, and password-manager items. The web client also supports ZIP exports and imports; password backups can be opened locally without signing in. |
| **Documents** | File and folder management, private storage, and family or public sharing. Shared files can also supply content for Markdown pages. |
| **Appointments** | Polls with proposed dates and voting links so participants can indicate when they are available. |
| **Weather** | Authenticated city search, current conditions, 24 hourly forecasts, and seven daily forecasts from Open-Meteo. |
| **Accounts** | Registration requests and approvals, role management, storage quotas, profile photos, password and passkey sign-in, passkey management, session revocation, two-factor authentication, and optional email notifications. |
| **Pages and photos** | Localized Markdown content and photo lists with separate public and family content. |
| **Games** | APIs for Skat, Backgammon, Chess, and game high scores. |

### Data protection and sharing

The browser encrypts protected content before sending it to the server and decrypts it using the user's data-protection key. For a new account without protected data, the user can explicitly generate and save a key in the portal. The server does not hold that key and cannot recover protected content if it is lost. Keep a separate copy in a safe place, and do not use your sign-in password as the data-protection key. The authenticated notes list includes each note's last-modified UTC timestamp as metadata, alongside its encrypted title.

Encryption does not apply to everything the server stores. Files uploaded directly to shared folders are unencrypted. Public files can be downloaded without signing in; family files require the `family` role. Users with the `usermanager` role manage accounts and can configure sharing for folders they own. Changing a folder's visibility does not retroactively change its existing files or subfolders.

Account activity includes successful password changes and resets, two-factor changes, and administrator role, sign-in and unlock changes. Administrative entries appear in the affected user's history and identify the administrator by ID. The history is deleted with the account.

The portal's import and export tools are documented in the [TsMynaPortal README](https://github.com/nylssoft/TsMynaPortal#back-up-and-restore-your-data).

## Run locally

Install the .NET 10 SDK and have a PostgreSQL server available. The included Docker Compose setup is optional.

### Start PostgreSQL

The supplied [compose.yaml](compose.yaml) starts PostgreSQL 17 on `127.0.0.1:5432` with database and user `apiserver`. From the repository root, choose a unique local password and set `POSTGRES_PASSWORD` in the same terminal you will use to start the API.

PowerShell:

```powershell
$env:POSTGRES_PASSWORD = 'replace-with-your-local-password'
```

Bash or Zsh:

```sh
export POSTGRES_PASSWORD='replace-with-your-local-password'
```

Then start the database:

```shell
docker compose up -d
docker compose ps
```

Data persists in the `myna-postgres-data` volume. Use `docker compose logs -f postgres` to diagnose startup issues and `docker compose stop` to stop the database without removing its data. **`docker compose down -v` deletes the local database volume and its data.**

### Configure and start the server

Use [appsettings-template.json](APIServer/appsettings-template.json) as a configuration reference. [New-AppSettings.ps1](APIServer/New-AppSettings.ps1), run from `APIServer`, creates an `appsettings.json` from the template only if that file does not already exist. For the Compose database, set the connection string without embedding the password:

```json
{
  "PostgresConnection": "Host=localhost;Port=5432;Database=apiserver;Username=apiserver"
}
```

Set your own signing keys and configure token issuer and audience before using account features. Keep secrets out of tracked configuration; use environment variables, .NET user secrets for local development, or your deployment's secret store. The following environment variables override the corresponding settings:

| Environment variable | Configuration setting |
| --- | --- |
| `POSTGRES_PASSWORD` | Password portion of `PostgresConnection` |
| `APPOINTMENT_SIGNKEY` | `Appointment:SignKey` |
| `PWDMAN_TOKEN_SIGNKEY` | `PwdMan:TokenConfig:SignKey` |
| `PWDMAN_TOKEN_LONGLIVEDSIGNKEY` | `PwdMan:TokenConfig:LongLivedSignKey` |
| `PWDMAN_FRIENDLYCAPTCHA_APIKEY` | `PwdMan:FriendlyCaptchaConfig:APIKey` ([guide](docs/friendly-captcha.md)) |
| `PWDMAN_EMAILSERVICE_CONNECTIONSTRING` | `PwdMan:EmailServiceConfig:ConnectionString` ([guide](docs/azure-communication-services-email.md)) |
| `PWDMAN_FAMILYACCESSTOKEN` | `PwdMan:FamilyAccessToken` |
| `WEATHER_API_KEY` | `Weather:ApiKey`; selects Open-Meteo's customer endpoints ([guide](docs/weather-api.md)) |

Run the server from the repository root:

```shell
dotnet run --project APIServer --launch-profile SkatAPI
```

The launch profile listens on `http://localhost:5000` and `https://localhost:5001`. If the development HTTPS certificate is missing or untrusted, configure it with `dotnet dev-certs https --trust` where supported. The server attempts to apply EF Core migrations at startup; check the startup log for database connection or migration errors before using account features.

Check [the version endpoint](http://localhost:5000/api/version). The index redirects to `/desktop`; configure a reverse proxy or frontend host to serve that route. To run the web client, follow the [TsMynaPortal development instructions](https://github.com/nylssoft/TsMynaPortal#development-and-builds); its default dev proxy targets port 5000. Initialize the first administrator in a restricted environment before making a fresh instance publicly reachable. Subsequent accounts use the registration approval workflow.

## API and integration guides

### API domains

- [Accounts API](docs/accounts-api.md): authentication, registration, profile, and user management.
- [Passkeys](docs/passkeys.md): registration and sign-in flows, configuration, and current limitations.
- [Notes API](docs/notes-api.md): encrypted note operations and timestamps.
- [Diary API](docs/diary-api.md): entries, monthly views, and dates with entries.
- [Documents and Contacts API](docs/documents-api.md): file and folder operations, sharing, and contacts.
- [Appointments API](docs/appointments-api.md): owner and participant access, votes, and access tokens.
- [Games API](docs/games-api.md): route families and game-session conventions.
- [Weather API](docs/weather-api.md): authenticated city search, current conditions, hourly and daily forecast response fields, limits, and Open-Meteo configuration.

### Integrations

- [Azure Communication Services Email](docs/azure-communication-services-email.md): ACS resource setup, sender configuration, localized templates, secrets, and delivery troubleshooting.
- [Friendly Captcha](docs/friendly-captcha.md): widget and API configuration, protected account flows, CSP considerations, and the current verification failure behavior.

## Configure content

- **Markdown:** Map page IDs to local files or document IDs in `PwdMan:Markdown`. Different languages can use different content. Set appropriate access roles for restricted pages and documents. See the [Markdown example](APIServer/sampledata/Example.md); the included legal and cookie notices are placeholders for site operators to customize.
- **Slideshows:** Configure separate JSON lists for [public photos](APIServer/sampledata/public-pictures.json) and [family photos](APIServer/sampledata/family-pictures.json). Entries can include captions and an alternate image for mobile displays.

The server retains images used by its sample content. Separately hosted clients supply their own artwork. Deployments with custom Markdown or photo lists must keep the images those configurations reference. Profile photos are stored in the database; the server no longer migrates legacy photo files automatically. Before upgrading another deployment or deleting its legacy files, verify that its photos have been migrated. Deploy the updated TsMynaPortal before removing the old server-hosted default profile icon from an existing deployment.

## Build and publish

Use the .NET 10 SDK to publish the API for Linux x64 from the repository root:

```shell
dotnet publish -c Release -r linux-x64 -p:PublishProfile=APIServer/Properties/PublishProfiles/FolderProfile.pubxml
```

The [publish profile](APIServer/Properties/PublishProfiles/FolderProfile.pubxml) produces a framework-dependent build in `APIServer/bin/Release/net10.0/linux-x64/publish`. It excludes `appsettings.json`, `appsettings.Development.json`, `sampledata`, and sample images; supply deployment configuration and content separately. Configure Markdown and slideshow paths to deployment-owned files, and deploy any images those files reference. Install the ASP.NET Core 10 runtime on the target host and serve the API over HTTPS. Build and host the clients separately, and configure routing for the API, translations, and server-hosted assets they use.

The same build is available through **Actions > Build Myna API Server > Run workflow**. The [workflow](.github/workflows/build.yml) publishes the Linux x64 output as the `build-<run number>` artifact.

## License

MynaAPIServer is released under the GNU General Public License, version 3 or later. See [LICENSE](LICENSE) and the [third-party notices](docs/third-party-notices.md).
