# Deploy to Vercel

The application uses Vercel Services: public files are served directly by the CDN, and dynamic routes run as a .NET 10 Linux container with an external PostgreSQL database. Vercel's Container Runtime and Services are in beta. The root `Dockerfile` enables ReadyToRun for Linux x64. `vercel.json` keeps HTTP port 8080 and Washington, D.C. (`iad1`), matching the supplied Neon database's AWS `us-east-1` region. If the database moves, update the function region too.

## 1. Create the database

Create PostgreSQL through the Vercel Marketplace (for example, Neon) or use an existing PostgreSQL service. Connect it to the Vercel project and obtain the connection URL. The application accepts `postgres://` and `postgresql://` URLs, including percent-encoded usernames/passwords, `sslmode` and `channel_binding` parameters. It also accepts an Npgsql connection string through `ConnectionStrings__DefaultConnection` when `DATABASE_URL` is absent.

Use `DATABASE_URL` for the runtime connection and `DATABASE_URL_UNPOOLED` for database setup. For Neon, the runtime hostname contains `-pooler` and the direct hostname does not. The supplied `sslmode=require` and `channel_binding=require` URL options are supported. Neon pooled URL connections use at most two local connections per app instance, alongside Neon's PgBouncer pool. Database setup rejects a Neon pooled hostname so migrations cannot accidentally use a transaction-pooling connection. This follows [Neon's serverless connection guidance](https://neon.com/docs/guides/serverless-connection-pooling).

The equivalent Neon/Vercel environment variable forms are also supported:

| Purpose | Accepted variables (in priority order) |
| --- | --- |
| Runtime URL | `DATABASE_URL`, `POSTGRES_URL`, `POSTGRES_PRISMA_URL` |
| Direct setup URL | `DATABASE_URL_UNPOOLED`, `POSTGRES_URL_NON_POOLING` |
| Runtime host components | `PGHOST`, or `POSTGRES_HOST` |
| Direct host components | `PGHOST_UNPOOLED`, or `POSTGRES_HOST_UNPOOLED` |
| Credentials and database components | `PGUSER` / `POSTGRES_USER`, `PGPASSWORD` / `POSTGRES_PASSWORD`, `PGDATABASE` / `POSTGRES_DATABASE` |

Blank values are ignored. Setup prefers a direct URL, then direct host components. Runtime prefers a runtime URL, then `ConnectionStrings__DefaultConnection`, then runtime components, with direct settings as a fallback. Component connections default to certificate-verified TLS and required channel binding; optional `PGSSLMODE`, `PGCHANNELBINDING`, `PGPORT` and `PGCONNECT_TIMEOUT` override those defaults. The `POSTGRES_URL_NO_SSL` alias is not selected. URL options take precedence over component options for the selected URL.

Keep all credentials in environment variables. If a database password was shared in chat or another public location, rotate it in Neon and update every configured URL/password variable. The examples use placeholders; no production password is stored in the repository.

This prepares a **new PostgreSQL database**. Existing SQL Server records are not automatically copied or deleted. Back up the existing database and transfer any existing guests, RSVP records, settings and accounts before switching a live site. SQL Server remains supported through `Database__Provider=SqlServer` and `ConnectionStrings__DefaultConnection`; override the PostgreSQL setting in Vercel if keeping an externally reachable SQL Server instead. A local SQL Server/LocalDB instance is not reachable from Vercel.

## 2. Initialize the database once

From the repository root on a computer with .NET SDK 10:

```powershell
.\deploy\vercel\Initialize-Database.ps1
```

The script prompts for the database URL, administrator email and password, runs PostgreSQL migrations and seeds the site settings. It restores the previous process environment afterward and does not write passwords to files. The password needs at least 12 characters, uppercase and lowercase letters, a digit and a symbol. Production setup does not create the development test guests. Keep the selected administrator credentials for login.

At the connection prompt, paste the complete direct PostgreSQL URL from Neon, starting with `postgresql://`, on one line. Do not paste a `psql` command, only the hostname, or the masked asterisks. Surrounding spaces/quotes and a `DATABASE_URL_UNPOOLED=` prefix are accepted. The Neon hostname must not contain `-pooler`. Leave the administrator email blank when an administrator already exists.

If setup reports an invalid connection format, it has not connected to the database or applied migrations. Check the value locally and run the script again; do not publish the URL or password in logs or messages.

Alternatively, set `ASPNETCORE_ENVIRONMENT=Production`, `Database__Provider=PostgreSql`, `DATABASE_URL_UNPOOLED` (or `POSTGRES_URL_NON_POOLING`), `AdminSeed__Email` and `AdminSeed__Password` in the process environment, then run:

```powershell
dotnet run --configuration Release --no-launch-profile -- --initialize-database
```

Repeat this command before deploying changes that introduce a database migration. PostgreSQL setup is explicit in every environment, including development; normal web startup does not migrate or seed PostgreSQL. Local SQL Server development retains its automatic bootstrap. Do not run setup during every container start or attach production initialization to preview builds. Initialization is also required once for a new production SQL Server database.

## 3. Configure Vercel and deploy

Import the Git repository into Vercel. Use the repository root as the project root and **Services** as the framework preset. For an existing Container project, change **Settings > Build and Deployment > Framework Preset** to **Services** and save before deploying this configuration. Leave project-level build, install and output directory overrides unset: each service owns its build settings, so a top-level `framework` field cannot be combined with `services` in `vercel.json`.

The `assets` service publishes `wwwroot` with output directory `.` as static files. Requests under `/css`, `/js`, `/images` and `/lib`, plus `/favicon.ico`, go to that service with their original paths and query strings. The `site` service builds the root Dockerfile; the final catch-all sends every other path, including RSVP/admin POSTs and photo uploads, to ASP.NET. There is no API prefix and no public HTML caching. Both services belong to the same deployment and use the existing domain and environment variables.

Keep `wwwroot` in the container as well: Razor computes version hashes and the carousel metadata from these same files. The static service uses the original bytes, so `asp-append-version` URLs still match. A static cache miss no longer starts a .NET instance. This requires the actual **Services** project preset; cache headers alone cannot provide this behavior in Container mode.

Add these environment variables in Project Settings:

| Variable | Purpose |
| --- | --- |
| `DATABASE_URL` (or `POSTGRES_URL`) | PostgreSQL pooled runtime connection URL. The Neon Marketplace integration can supply it automatically. |
| `DATABASE_URL_UNPOOLED` (or `POSTGRES_URL_NON_POOLING`) | Direct connection for the environment running database setup; ignored during normal runtime when a runtime URL is configured. |
| `GoogleDrive__CredentialsBase64` | Optional service-account JSON encoded as Base64, for Workspace Shared drives when no OAuth client is configured. |
| `GoogleDrive__OAuth__ClientId`, `GoogleDrive__OAuth__ClientSecret`, `GoogleDrive__OAuth__RedirectUri` | OAuth Web client for a personal Gmail Drive. Follow the [personal Drive setup guide](google-drive-oauth.md), then connect the account and prepare the folder in gallery settings. |
| `RsvpEmail__*` | Optional SMTP configuration; see `.env.example`. Notifications are disabled by default. |
| `RsvpVerification__Email__Enabled` | Enable RSVP verification emails using the SMTP settings above. See the [step-by-step Gmail/Vercel setup guide](rsvp-verification.md) for values and where to obtain them. |

The bootstrap admin variables are only needed in the environment running the setup command, and can be removed afterward. `.env.example` lists the available secret settings. ASP.NET does not automatically load `.env` files; use process environment variables for local commands. Keep preview deployments on their own database or database branch so they cannot change production RSVPs. Do not point an uninitialized preview database at the app and expect startup to create its tables.

Deploy through the Vercel Git integration or `vercel --prod`. The app stores authentication/antiforgery keys in `DataProtectionKeys`, so different instances can read the same login cookies and form tokens. Do not set a filesystem key path on Vercel. `Hosting__Vercel=true` is supplied by `vercel.json` to process HTTPS headers from Vercel's managed ingress; only enable this setting when the container is behind that trusted ingress.

After deployment, verify:

- `/health/live` returns 200 when the application process is running.
- A first request to `/images/navbar.png` or a versioned `/js/site.js` is served without a `site` function invocation. Confirm the asset's service/source in Observability and that asset requests no longer produce application-start logs. `x-vercel-cache: MISS` is normal for a first static CDN request; subsequent requests can show `HIT`.
- `/health` returns 200 when the database is reachable, PostgreSQL migrations are applied, essential tables exist and initial site/photo settings have been seeded. It returns 503 for incomplete setup; details remain in server logs.
- The home, information and RSVP pages load, and administrator login works.
- Email verification works and a test RSVP saves successfully. Configure SMTP and enable email verification before opening RSVPs.
- If photos are enabled, send a photo larger than 4.5 MB and check it appears in the admin list and Drive.

## 4. Enable Google Drive photos

For a **personal Gmail account**, use the [Google Drive OAuth setup](google-drive-oauth.md). Configure the three OAuth client variables, connect the account in **Admin → Gallery settings**, and click **Prepare photo folder**. The app creates a private folder in the authorized user's My Drive and fills in its ID. Uploads use that user's storage, and the official Google SDK renews access automatically. The server stores protected tokens in the existing Identity token table; no migration is needed.

For a **Google Workspace Shared drive**, the service-account configuration remains available when no OAuth client is selected. Enable the Google Drive API, create a service account, grant it upload access to a shared drive, and enter the destination folder ID under Admin > Photos > Settings. Service accounts do not have personal Drive storage quota; sharing a personal My Drive folder with a service account is insufficient.

Set either `GoogleDrive__CredentialsBase64` or `GoogleDrive__CredentialsJson` in Vercel. For example, to copy the Base64 value locally without displaying it:

```powershell
$credentialBytes = [IO.File]::ReadAllBytes('C:\private\drive-service-account.json')
[Convert]::ToBase64String($credentialBytes) | Set-Clipboard
```

Paste it as the environment variable value, clear the clipboard, and redeploy. Keep the original credentials file outside the repository. `GoogleDrive__CredentialsPath` remains available for local hosting; the Vercel image excludes credential files. Never put the private key into browser code.

The browser sends 2 MiB chunks to the application, which forwards them through Drive's resumable upload API. Every request remains below Vercel's 4.5 MB body limit, while the configured per-photo limit (15 MB by default) is preserved. Upload positions and expiring session tokens work across instances. Interrupted chunks can be retried without duplicate photo records; the page reports progress and allows retrying. JavaScript is required for large uploads; the fallback form accepts less than 4 MB combined. Upload windows use `Europe/Lisbon`, including summer time.

## Local verification

See [Reducing Vercel compute usage](performance.md) for cache lifetimes, invalidation across instances, RSVP polling and production CDN verification.

```powershell
dotnet test tests/CasamentoTatianaDiogo.Tests/CasamentoTatianaDiogo.Tests.csproj
node --test tests/rsvp-presence.Tests.cjs
npm ci --prefix tests/vercel --ignore-scripts --no-audit --no-fund
npm test --prefix tests/vercel
dotnet publish CasamentoTatianaDiogo.csproj -c Release
docker build -t casamento-vercel .
docker run --rm --env-file .env.docker -p 8080:8080 casamento-vercel
```

For the last command, create an ignored `.env.docker` containing real `DATABASE_URL` and any optional integration settings. Initialize the target database first. Use one `NAME=value` entry per line without shell assignments or surrounding quotes. The container runs as a non-root user. Application files are read-only at runtime; only request buffering may use temporary scratch space.

The regression suite checks PostgreSQL migrations and timestamp mappings, shared protection keys, Lisbon daylight saving time, upload limits, chunk retries and HTTP routes. Its isolated application database is SQLite; it does not contact your production database or Drive account.

The Docker build restores and publishes the same Linux runtime identifier with `PublishReadyToRun=true`. For a comparison image or temporary rollback, build with `--build-arg PUBLISH_READY_TO_RUN=false`; this changes compilation without changing features. ReadyToRun increases image size, so measure first-request latency and Active CPU after deployment as well as local startup times.

PostgreSQL connections default to `GSS Encryption Mode=Disable` to avoid Npgsql 10 probing absent Kerberos libraries. TLS and channel binding remain configured as before. Native Npgsql strings can explicitly select another GSS mode; PostgreSQL URLs accept `gssencmode`, and component configuration accepts `PGGSSENCMODE`.

## HTTP 500 after the first deployment

If the runtime logs show `42P01: relation "WeddingSettings" does not exist` or `relation "SiteContents" does not exist`, the application can reach PostgreSQL but its schema has not been initialized in the database/branch used by the deployment.

Run the initialization command from the repository root:

```powershell
.\deploy\vercel\Initialize-Database.ps1
```

Use the direct/unpooled connection URL for **the same Neon branch and database** as Vercel's runtime `DATABASE_URL`, then provide the initial administrator email/password locally. Wait for `Database initialized successfully.` before reloading the website. Initializing another branch or database will not fix the deployed site's missing tables. If the deployed runtime URL is already correct, creating the tables does not itself require a redeploy; changes to environment variables do require one.

The error page uses a separate layout without database queries, so a database failure can still display a recovery message and request reference. A redeploy installs this error-page/readiness improvement; initializing the production database resolves the missing-table cause.

## References

- [Vercel Container Runtime](https://vercel.com/docs/functions/runtimes/container)
- [Vercel Function limits](https://vercel.com/docs/functions/limitations)
- [Postgres on Vercel](https://vercel.com/docs/postgres)
- [Google Drive resumable uploads](https://developers.google.com/workspace/drive/api/guides/manage-uploads)
- [Google Shared drive support](https://developers.google.com/workspace/drive/api/guides/enable-shareddrives)
