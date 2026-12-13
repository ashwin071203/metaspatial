# Deployment

## Container stack

`docker compose --profile app up -d --build` runs three containers:

| Service | Image | Exposed |
|---|---|---|
| postgres | postgres:17-alpine | 127.0.0.1:5442 (for local tools only) |
| api | `src/Metaspatial.Api/Dockerfile` (ASP.NET Core 10, non-root `app` user) | not published; reached via nginx |
| web | `web/Dockerfile` (nginx serving the SPA, proxying `/api`) | 127.0.0.1:8088 |

## First start

1. `cp .env.example .env` and set a strong `POSTGRES_PASSWORD` (at least 12 characters, no placeholder).
2. `docker compose --profile app up -d --build`.
3. `docker compose logs api` prints the one-time **setup code** (unless you set `SETUP_CODE`). Open the web app, enter it and
   create the organization and its first administrator. The code stops working once setup is done.
4. As the administrator, add sites, products, suppliers, carriers and vehicles under **Master data** (forms or CSV), invite
   colleagues under **Members**, then import opening stock under **Inventory → Import CSV**.

## Configuration

| Setting | Purpose |
|---|---|
| `APP_ENVIRONMENT` (compose) → `ASPNETCORE_ENVIRONMENT` | `Production` (default). `Staging` only for local demos. |
| `ConnectionStrings__Metaspatial` | PostgreSQL connection string |
| `Seed__Demo` / `Seed__DemoPassword` | Fictional demo companies. Refused in Production unless showcase mode is on. |
| `Demo__OneClick` | Showcase mode (with `Seed__Demo`): the sign-in page shows "Try the demo company" with one button per role, labelled "Fictional data". Only the seeded demo accounts can be signed into this way, and only while all their memberships are in the demo organization. In that organization members, roles, master data and workspace settings are read-only and the shared demo passwords cannot be changed. Real organizations on the same server are unaffected. |
| `Setup__Code` | Optional fixed first-run setup code (≥ 12 characters). Empty: one is generated and logged. |
| `Setup__RequireCode` | Default `true`. Only local development sets it to `false` (no code on the setup page). Even then the code is waived only for requests from the server machine itself. Refused in Production. |
| `Database__MigrateOnStartup` | `true` applies migrations at start. For controlled releases use `false` and migrate as a release step. |
| `DataProtection__KeysPath` | Directory for cookie-encryption keys (mounted volume `dpkeys`). Required in Production. |
| `ReverseProxy__Enabled` | Trust `X-Forwarded-*` from the proxy. Only enable when the API is not directly reachable. |
| `RateLimiting__LoginPerMinute` | Login attempts per IP per minute (default 10). |
| `Tracking__RetentionDays` | Days that drivers' GPS positions are kept before they are deleted (default 30, 1 to 365). GPS links only work on phones when the site is served over HTTPS. |
| `ANTHROPIC_API_KEY` | Optional. Lets Claude read free-form directives; without it the built-in reader is used. |

Secrets come from the environment (`.env` for compose, a secret store in production), never from source.

### Start-up checks

In `Production` the API refuses to start, listing every problem at once, when:

- the demo seed is on without showcase mode (`Demo__OneClick`); showcase mode is the only way demo data is accepted in Production, because it is locked and clearly labelled;
- the database password is a placeholder (`change-me`, `password`, …) or shorter than 12 characters;
- `DataProtection__KeysPath` is unset (every restart would sign everyone out);
- `Setup__RequireCode` is `false`;
- `Setup__Code` is set but shorter than 12 characters;
- `ANTHROPIC_API_KEY` is set to something that is not an Anthropic key.

In other environments the same findings are logged as warnings.

## Security headers

| Layer | Headers |
|---|---|
| nginx (`web/security-headers.conf`, included in every location that sets its own headers) | `Content-Security-Policy` (self only; inline styles allowed for the 3D/chart libraries; no framing), `X-Content-Type-Options`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Cross-Origin-Opener-Policy`, `Permissions-Policy`; `server_tokens off`; 4 MB request limit |
| API | `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` on API responses, the same nosniff/frame/referrer/COOP/Permissions headers, `Cross-Origin-Resource-Policy: same-origin`, and HSTS outside Development (sent on HTTPS requests only) |

Cookies are `HttpOnly`, `SameSite=Strict`, and `Secure` once traffic is HTTPS. State-changing API calls also require the
`X-Metaspatial-Client` header (CSRF defence).

## TLS

Terminate TLS at your load balancer or ingress in front of the `web` container and forward `X-Forwarded-Proto`. Cookies use
`SecurePolicy=SameAsRequest`, so they are marked `Secure` once traffic is HTTPS and `ReverseProxy__Enabled` forwards the
scheme. Add `Strict-Transport-Security` at the TLS terminator too, since it fronts the static files.

## Migrations as a release step

```bash
dotnet ef migrations bundle -p src/Metaspatial.Infrastructure -s src/Metaspatial.Api -o efbundle
./efbundle --connection "<connection string>"
```

## Backup and restore

Dumps are PostgreSQL custom-format files (compressed, restorable table by table). They contain every business record and
user account, so store them encrypted and off this machine.

```bash
scripts/backup.sh [database] [output-dir]            # default: metaspatial ./backups
scripts/restore.sh <dump-file> [database] [--yes]    # asks you to type the database name unless --yes
```

```powershell
scripts\backup.ps1 [-Database metaspatial] [-OutDir backups]
scripts\restore.ps1 -File backups\metaspatial-<stamp>.dump [-Database metaspatial] [-Yes]
```

- Backup checks that the dump is readable (`pg_restore --list`) before keeping it.
- Restore replaces everything in the target database in one transaction (`--clean --if-exists --single-transaction`);
  it creates the database if missing. Stop the `api` container first (`docker compose stop api`) and start it after.
- Rehearse restores: restore into a scratch database (`scripts/restore.sh <file> metaspatial_restore_check --yes`),
  check it, then `docker compose exec postgres dropdb -U metaspatial metaspatial_restore_check`.
- Schedule backups with cron / Task Scheduler; nothing in the stack runs them for you.

The cookie-encryption keys (`dpkeys` volume) are not in the database. Losing them only signs everyone out.

## Known limits

- One API instance: the simulation and demand-refresh hosts and the per-workspace lock are in-process.
- Purchase orders are received in full (no partial receipts); lost margin from stock-outs is not measured in live workspaces.
