# Deployment guide (AI features)

This covers the AI additions. For the base production setup (start-up checks, headers, backup and restore), see
[DEPLOYMENT.md](DEPLOYMENT.md).

## What runs where

| Service | Image | Exposure | Needed for |
|---|---|---|---|
| `postgres` | `metaspatial-postgres:17-pgvector`, built from `db/Dockerfile` (postgres:17-alpine + pgvector 0.8.1) | `127.0.0.1:5442` | Everything |
| `api` | `src/Metaspatial.Api/Dockerfile` | via `web` | Everything |
| `ml` | `ml/Dockerfile`, target `runtime` | compose network; `127.0.0.1:8090` for a host-run API | Forecasts, optimisation, copilot uploads/embeddings/reranking, Control Tower optimise step |
| `web` | `web/Dockerfile` | `127.0.0.1:8088` | UI |

**Without the ML service** the app runs normally:
- AI pages say the service is not configured;
- directives skip the optimise step;
- simulations still run, on average daily demand;
- the copilot answers from already-indexed documents by keyword only (uploads need the service).

**Without an API key** every AI feature works:
- directives use the deterministic parser;
- copilot answers are extractive (quoted passages).

## Steps

1. **Configure:** `cp .env.example .env`, then set:
   - `POSTGRES_PASSWORD`;
   - `ML_INTERNAL_TOKEN` (`openssl rand -hex 24`, at least 24 characters; the ML service refuses every call until it is set);
   - optionally `ANTHROPIC_API_KEY`. Never commit `.env`.
2. **Start:** `docker compose --profile app up -d --build`.
   - The first ML build downloads Python wheels and the embedding and reranker models (several hundred MB); later builds are
     cached.
   - The Dockerfile installs exact versions from `ml/requirements.lock` and retries flaky downloads.
3. **Migrations** run on API start (`Database:MigrateOnStartup`). All AI migrations are additive. `KnowledgeBase` installs
   the `vector` extension when the image provides it; on a plain PostgreSQL it skips it, and vector search uses an exact scan
   in the API.
4. **Check** that it works:
   - `GET /api/v1/workspaces/{id}/intelligence/status` reports `reachable: true`;
   - the Knowledge Copilot page accepts an upload.

**Local development** (API on the host):
- `docker compose --profile ml up -d --build`;
- then set `Ml__BaseUrl=http://127.0.0.1:8090` and `Ml__InternalToken=<same token>` in the API's user secrets or environment.

## Upgrading an existing database to pgvector

The `postgres` service now builds from `db/Dockerfile` on the **same Alpine base** as before, so the existing `pgdata` volume
is used as is.

1. Back up (`scripts/backup`).
2. `docker compose build postgres && docker compose up -d postgres`.
3. Restart the API.

The `KnowledgeBase` migration has already run by then, so install the extension once by hand:
`docker compose exec postgres psql -U metaspatial -d <db> -c "CREATE EXTENSION IF NOT EXISTS vector;"`. Until you do, the
API uses the exact in-application scan. Results are the same; it is slower with many documents.

## Hardening already in place

- **ML container:**
  - read-only root filesystem, `/tmp` on tmpfs;
  - non-root user (uid 10001), `no-new-privileges`;
  - models baked in at build time (no runtime downloads);
  - 10 MB request cap on uploads;
  - internal token compared in constant time.
- **No public ML exposure:** the ML service is never published on a public interface. The API is the only caller.
- **Upload limits:** 10 MB per upload, checked on the request, the form, the stream and in the ML service. The file type is
  sniffed from its content.

## Not verified here

Deployment to a cloud host has not been performed or tested as part of this work. The compose stack is the reference
deployment.
