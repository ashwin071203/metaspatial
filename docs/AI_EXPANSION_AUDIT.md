# AI expansion: repository audit

_Audit date: 2026-12-10. Scope: the repository at commit `a090afe` (branch `main`), checked against the code, not only the documentation._

## How this audit was done

- Read `README.md`, `DEVELOPMENT_STATUS.md`, `docs/ARCHITECTURE.md` (44 ADRs) and `docs/DEPLOYMENT.md`.
- Read the code paths every AI feature has to plug into: hosting and middleware (`Api/Program.cs`), the workspace endpoint group and its access filter, permissions, the stock ledger, demand refresh, the directive workforce and its executor, proposals, approval and execution, the EF model and tenant filters, the test host.
- Ran the existing backend suite before changing anything: **131 / 131 passed** (`dotnet test`, Testcontainers PostgreSQL 17, 1 min 10 s).
- Checked the machine's toolchain: .NET SDK 11.0.100 (projects target net10.0), Node 24.8, Docker 28.4. **There is no local Python**, so the Python service is built, run and tested in Docker.

## 1. Existing architecture

A modular monolith, as documented, and the code matches the documentation:

```
React 19 SPA (Vite, CSS Modules + tokens, R3F 3D twin, TanStack Query, SignalR client)
        │  same origin, cookie session, X-Metaspatial-Client CSRF header
ASP.NET Core 10 minimal APIs  ── /api/v1/workspaces/{workspaceId}/…  (WorkspaceAccessFilter: member → 404, permission → 403, fail closed, denials audited)
        │
Application (use cases, deterministic simulation engine, directive workforce, proposals)   Domain (entities + invariants)
        │
Infrastructure (EF Core 10 + Npgsql, Identity, audit writer, Anthropic SDK reader, seeding)
        │
PostgreSQL 17 (schemas per module, global tenant query filters, xmin concurrency)
```

Background work runs in-process: `SimulationHost` (demo clock), `DirectiveRunner` (channel-backed directive queue with restart recovery) and `DemandRefreshHost` (hourly demand-rate refresh in live workspaces). SignalR pushes clock, events, directive and proposal changes.

## 2. Implemented and verified features

Verified by reading the code and by the passing test suite (tests named in brackets):

| Area | What exists | Evidence |
|---|---|---|
| Identity, sessions | Identity cookies, lockout, login rate limit, security-stamp revalidation every minute | `Program.cs`, `SecurityTests` |
| Tenancy | Global query filter on every `IWorkspaceScoped` entity; membership resolved per request | `AppDbContext.ApplyTenantFilters`, `SecurityTests`, `BusinessQueryTests` |
| RBAC | 20 permissions, per-role approval limits, fail-closed endpoint filter, audited denials | `Permissions.cs`, `WorkspaceAccessFilter` |
| Stock ledger | Append-only movements; balances never below zero or below reserved; dated history; sales history as zero-delta demand records | `StockLedger`, `StockMovement`, `LiveOperationsTests` |
| CSV import | Per-row validation, dry run, all-or-nothing commit, for master data and operations | `ImportRunner`, `MasterDataTests` |
| Procurement, logistics, finance | Live POs (placed → received/cancelled, limit-checked), shipments (planned → departed → delivered), finance summary | `ProcurementService`, `LogisticsService`, `OperationsTests`, `LiveOperationsTests` |
| Directive workforce | Six deterministic agents as a persisted task graph with budgets, retries, skip-on-failure and restart recovery | `DirectiveExecutor`, `Workforce`, `DirectiveTests` |
| Approvals | Proposal snapshot, routing by limit, no self-approval, reject needs a reason, re-validation and execution in one transaction, xmin against double decisions | `Proposal`, `ProposalService`, `ProposalExecutor`, `ProposalTests` |
| Simulation | Deterministic, step-size-independent engine; checkpoints; control-vs-variant scenarios on the same engine | `SimulationEngine`, `ScenarioRunner`, `SimulationTests`, `ScenarioTests` |
| 3D twin | Network and interiors, quality tiers, 2D fallback, proposal ghosts, plan overlay | `features/twin/*`, Playwright suite (22 tests, last run 2026-12-10 per status file; not re-run in this audit) |
| Optional LLM | Claude reads directive wording into validated structured requirements; rules fallback; off without a key | `ClaudeDirectiveAssistant`, `DirectiveAiTests` |
| Production safety | Start-up refusal of unsafe configuration; security headers; backup and restore scripts | `StartupChecks`, `StartupChecksTests` |

## 3. Partially implemented features

- **Demand forecasting.** The live demand rate is a trailing 28-day average of recorded sales (ADR 40); the workforce's demand agent multiplies it by 1.15 at weekends. There is no model, no backtest, no accuracy measurement, no horizon beyond the directive's and no prediction interval. ADR 40 explicitly leaves room for a model "behind the same field".
- **Optimisation.** The logistics agent allocates transfers greedily (most urgent first, hub first, then nearest DC) and loads trucks first-fit. It respects stock and truck capacity, but it does not minimise cost and does not prove optimality. Procurement is a fixed spot-buy rule (+8 %, 72 h).
- **Simulation under uncertainty.** The engine and `SupplyProjection` are deterministic. The demo engine draws daily demand from a seeded ±30 % hash, but plans never see a distribution: no Monte Carlo, no percentiles.
- **Explanations.** Every plan carries its assumptions, formulas and caveats as text. There is no model registry, no record of model versions, no input fingerprint and no feature attribution.
- **Documents.** CSV only; no document store, no upload of PDF/DOCX/TXT/MD, no retrieval.

## 4. Missing features (relative to the six requested capabilities)

1. ML demand forecasting service (models, backtesting, metrics, intervals, model comparison, stored runs).
2. OR-Tools optimisation for transfers, procurement and vehicle allocation with explicit feasibility.
3. Monte Carlo simulation and predicted-state overlays on the twin.
4. An orchestration layer that calls forecasting, optimisation and simulation tools.
5. RAG: document ingestion, chunking, embeddings, pgvector, hybrid retrieval, citations, document-level access.
6. Governance: model registry, recommendation records with evidence, SHAP attributions and a unified explanation view.

## 5. Technical weaknesses found

| Weakness | Impact | Plan |
|---|---|---|
| Agents are synchronous static functions run with `Task.Run` | Cannot await an external ML or optimisation call inside an agent | Introduce async agent steps for the tools that need them; keep the pure ones as they are |
| Proposals require a directive (`DirectiveId`, `DirectiveNumber` not null) | An optimisation run cannot enter the approval workflow without a directive | Make the proposal source explicit (directive or optimisation run); keep every approval rule in `Proposal` |
| Proposal numbering is `COUNT(*) + 1` | Two simultaneous proposals can collide; today this is caught as a 409 retry message | Keep (the unique index protects integrity); note it |
| `DemandRefreshHost` and `DirectiveRunner` assume one API instance | Scale-out needs leasing | Documented already (ADR 13, 18); unchanged by this work |
| No Python, no ML, no vector extension in the stack | Prerequisites for every new capability | Add a Python service and a pgvector-enabled PostgreSQL image (section 10) |
| Request bodies are only JSON or `text/csv`; no multipart handling | Document upload needs a new, size-limited, type-checked path | Add multipart upload with an allow-list, magic-byte checks and size limits |

## 6. Database changes required

All new tables are workspace-scoped (`IWorkspaceScoped`), so the existing global query filter isolates them with no extra code. New schemas keep module boundaries:

- `intelligence`: `forecast_runs`, `forecast_series` (one per stock position in a run, with the chosen model and its metrics), `forecast_points` (date, prediction, lower and upper bound, actual when known), `forecast_evaluations` (per model per series: MAE, RMSE, WAPE, MASE, folds), `feature_attributions` (SHAP values per series).
- `optimization`: `optimization_runs` (kind, objective, solver, status, input fingerprint, assumptions, constraints, cost, savings, explanation) and normalised recommendation lines.
- `simulation`: `monte_carlo_runs` with stored percentile results (the existing `simulation` schema is reused).
- `governance`: `model_versions` (the model registry), `ai_recommendations` and `ai_recommendation_evidence`.
- `knowledge`: `documents`, `document_chunks` with a `vector(384)` column and a generated `tsvector` for hybrid search.
- `approvals.proposals`: nullable `directive_id`, new `source_kind` / `source_id` columns (additive, back-filled to `directive`).

Every migration is additive. No existing column is dropped or retyped.

## 7. API changes required

The existing convention is `/api/v1/workspaces/{workspaceId}/…` behind `WorkspaceAccessFilter`. The requested flat routes (`/api/v1/intelligence/forecasts`) would bypass that filter's tenant resolution, so the new routes follow the existing convention instead, e.g. `POST /api/v1/workspaces/{id}/intelligence/forecasts`. All existing routes stay unchanged. The full list is in `docs/API_REFERENCE.md`.

New permissions (added to the catalogue and granted by default to the same roles that hold the closest existing permission):
- `intelligence.read`, `intelligence.run` (forecasts, optimisation, Monte Carlo);
- `knowledge.read`, `knowledge.manage` (documents).

## 8. Security risks

| Risk | Mitigation |
|---|---|
| ML service reachable from outside | Not published in compose (internal network only); development binds 127.0.0.1; every call carries a shared internal token compared in constant time; the API refuses to start in Production with a missing or short token |
| ML service writes business data | It has no database credentials. It receives data in the request and returns numbers; only .NET writes |
| Prompt injection through documents | Retrieved text is passed as quoted, delimited data with an instruction that it carries no authority; the model has no tools in the answer step; operational facts come from database queries, not documents |
| Cross-tenant retrieval | Chunks carry `workspace_id`; retrieval runs through the tenant-filtered context; vector search SQL adds an explicit `workspace_id = @ws` predicate as a second guard |
| Private documents | Documents have a visibility (workspace or restricted to roles); retrieval filters by the caller's role |
| Malicious uploads | Extension and content-type allow-list, magic-byte check, 10 MB limit, extraction in the ML container with page and character caps; the original file is not served back |
| AI acting without approval | AI produces recommendations only; anything that changes stock, orders or shipments becomes a `Proposal` and goes through the existing rules (limit, no self-approval, re-validation) |

## 9. Performance risks

- Forecasting trains per stock position. A workspace with thousands of positions needs batching and a time budget per run; the service caps series per request and the run records what was skipped and why.
- OR-Tools solves are bounded by a time limit; a run that stops at the limit reports `FEASIBLE` (not `OPTIMAL`) with the gap.
- Monte Carlo is O(runs × days × positions); runs are capped (default 500, max 2,000) and the scope is limited to the positions in question.
- Embedding on CPU: about 100–300 chunks per second for a small model; uploads are processed in the request with a size cap, or rejected with a clear message.

## 10. Compatibility considerations

- **PostgreSQL image.** pgvector is not in `postgres:17-alpine`. Switching the local container to the Debian-based `pgvector/pgvector:pg17` would reuse a data directory initialised under musl with glibc, which can silently change text collation order and corrupt indexes. Instead, a custom image builds pgvector **on the same `postgres:17-alpine` base**, so existing volumes, including the owner's live database, keep working unchanged. Tests use a fresh container and can use either.
- **No Python locally.** The Python service runs in Docker for development, tests and production.
- **LLM optional.** Without `ANTHROPIC_API_KEY`, every new capability still works: forecasting, optimisation, simulation, retrieval (with extractive answers instead of generated ones) and explanations.
- **Demo data.** Demo workspaces remain opt-in. Forecasts in a live workspace use only recorded sales; when history is short, the run says what is missing instead of forecasting.
- **Existing directive plans** keep working with no ML service: the workforce falls back to the trailing average and says so in its assumptions.

## 11. Orchestration decision

The brief asks for Semantic Kernel "or the existing compatible orchestration framework", without introducing a second framework. The repository already has one: the directive workforce, a persisted task graph whose six agents (supervisor, demand, inventory, logistics, procurement, finance) match the requested specialists almost one to one, with budgets, retries, restart recovery, live progress and a path into approvals. Adding Semantic Kernel next to it would create two orchestrators for the same job. **The AI Control Tower is therefore built by upgrading the existing workforce:** the demand agent calls the forecasting model, logistics and procurement call the optimiser, a new validation agent checks the plan, a Monte Carlo step measures risk, and the LLM stays optional and outside the decision path (ADR 34).

## 12. Recommended implementation sequence

1. Foundation: Python service (FastAPI) with internal auth, health and versioned routes; pgvector image; .NET typed client with timeouts and retries; permissions; migrations.
2. Demand Intelligence: forecasting with backtesting and model comparison; stored runs; API; UI page; directive demand agent uses the latest forecast.
3. Optimisation: OR-Tools models for transfers, procurement and vehicle allocation; stored runs; submission into approvals.
4. Predictive twin: Monte Carlo on the same projection model; predicted-risk overlay and proposed transfers on the twin.
5. Control Tower: async tool steps in the workforce; validation agent; investigation view.
6. RAG copilot: upload, extraction, chunking, embeddings, hybrid retrieval, citations, access control.
7. Governance: model registry, recommendation evidence, SHAP view, unified explanation panel.
8. Verification: all suites, clean-database migration, Docker build, documentation.
