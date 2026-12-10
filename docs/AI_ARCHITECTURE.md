# AI architecture

METASPATIAL's AI features follow one loop: **Predict → Optimize → Simulate → Explain → Validate → Approve → Execute**.
Every step that changes operational data goes through the existing proposal and approval rules. No AI component writes stock,
shipments or orders directly.

| Step | Component | Where | Changes data? |
|---|---|---|---|
| Predict | Demand Intelligence: backtested forecasts (statistical baselines, scikit-learn, XGBoost) | ML service `/v1/forecast`, `ForecastService` | Stores forecast runs only |
| Optimize | OR-Tools CP-SAT: transfers, procurement, vehicle allocation | ML service `/v1/optimize/*`, `OptimizationService` | Stores optimisation runs only |
| Simulate | Seeded Monte Carlo stock-out simulation (the predictive twin) | `RiskSimulationService` (.NET) | Stores simulation runs only |
| Explain | Solver explanations, binding constraints, TreeSHAP forecast attributions, decision lineage | ML service, `GovernanceService` | No |
| Validate | Re-validation of stock, fleet and suppliers at execution | `ProposalExecutor` | No (refuses stale plans) |
| Approve | Segregation of duties, approval limits, cooling-off | `ProposalService` | Records the decision |
| Execute | Planned shipments and purchase orders | `ProposalExecutor` | **Yes, only here** |

The Knowledge Copilot (RAG over uploaded documents) sits beside this loop: it answers questions with citations and has no
ability to act.

## Components

```
Browser (React 19, R3F)                         ── /api/v1 ──►  Metaspatial.Api (.NET 10, modular monolith)
  Demand Intelligence · Optimization Center                       ├─ WorkspaceAccessFilter (membership 404, permission 403)
  Risk Simulation · Knowledge Copilot                             ├─ Application services (forecast, optimisation, simulation,
  Approvals (decision lineage) · Twin overlays                    │   knowledge, governance, directives, proposals)
                                                                  ├─ PostgreSQL 17 (+ pgvector when installed)
                                                                  ├─ Internal ML service (FastAPI) ── X-Internal-Token
                                                                  └─ Optional: Claude (Anthropic SDK) for directives + copilot answers
```

- **ML service** (`ml/`, Python 3.12, FastAPI): forecasting, OR-Tools optimisation, document extraction, local embeddings
  (`BAAI/bge-small-en-v1.5`, 384 dims) and a cross-encoder reranker (`Xenova/ms-marco-MiniLM-L-6-v2`). It runs on the
  internal Docker network. Every call except `/health` requires `X-Internal-Token` (at least 24 characters). In compose it is
  published only on `127.0.0.1`, for a locally run API. The container runs read-only as a non-root user, with models
  downloaded at build time, so it works offline.
- **API client** (`MlServiceClient`): per-attempt timeouts and retries. Outages map to **503** (`MlUnavailableException`),
  rejected inputs to **422** (`MlRejectedException`). With `Ml:BaseUrl` empty, `DisabledMlService` is used and AI pages say the
  service is not configured.
- **Language model (optional)**: with `ANTHROPIC_API_KEY` (or `ant auth login` plus `Ai:Enabled=true`), Claude reads
  directives and writes copilot answers. Without it, everything still works: the directive parser is deterministic, and the
  copilot answers extractively.

## Principles enforced in code

1. **AI never mutates data directly.** Forecasts, optimisation runs, simulations and copilot answers are stored as records.
   Only an approved proposal executes, after re-validation.
2. **AI acts with the caller's authority.** Every endpoint is workspace-scoped and permission-checked. The copilot searches
   only documents the caller's role may read, and the workspace filter is applied inside the search SQL.
3. **No fabricated claims.**
   - "Optimal" is shown only when CP-SAT proves it. A database check constraint and a domain guard both enforce this.
   - Forecast accuracy comes from rolling-origin backtests (MAE, RMSE, WAPE, MASE). MAPE is not used.
   - Copilot citations are checked against the passages actually retrieved, and an answer that cites anything else is discarded.
   - Simulated quantities are labelled as such.
4. **Constraints are never silently relaxed.** Infeasible optimisation runs are reported as infeasible, with reasons. A
   "full coverage" alternative is computed separately and labelled.
5. **Reproducibility.** Inputs are fingerprinted (SHA-256) and simulations are seeded. Model versions are recorded in the
   registry (`/intelligence/models`).

## Data model (additive migrations)

| Schema.table | Purpose | Migration |
|---|---|---|
| `intelligence.forecast_runs`, `forecast_series`, `forecast_evaluations`, `forecast_points`, `feature_attributions` | Forecasts with backtest scores and SHAP | `DemandIntelligence` |
| `governance.model_versions` | Model registry (global) | `DemandIntelligence` |
| `intelligence.optimization_runs`; `proposals.source`, `optimization_run_id` (`directive_id` made nullable) | Optimisation and proposals from it | `OptimizationEngine` |
| `intelligence.risk_simulations` | Monte Carlo runs | `PredictiveTwin` |
| `knowledge.documents`, `chunks` (with a generated `search_vector` tsvector, GIN index), `queries` | Copilot | `KnowledgeBase` |

The `KnowledgeBase` migration creates the `vector` extension only if the server offers it and the role may install it. The
schema is identical either way (embeddings are `real[]`).

## Related documents

[DEMAND_INTELLIGENCE](DEMAND_INTELLIGENCE.md) · [OPTIMIZATION_ENGINE](OPTIMIZATION_ENGINE.md) ·
[PREDICTIVE_DIGITAL_TWIN](PREDICTIVE_DIGITAL_TWIN.md) · [AI_CONTROL_TOWER](AI_CONTROL_TOWER.md) · [RAG_COPILOT](RAG_COPILOT.md) ·
[AI_GOVERNANCE](AI_GOVERNANCE.md) · [API_REFERENCE](API_REFERENCE.md) · [TESTING_AND_VERIFICATION](TESTING_AND_VERIFICATION.md) ·
[DEPLOYMENT_GUIDE](DEPLOYMENT_GUIDE.md)
