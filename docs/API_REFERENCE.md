# AI API reference

All routes are under `/api/v1/workspaces/{workspaceId}`.
- **Auth:** they require a signed-in member of the workspace (404 otherwise) and the listed permission (403 otherwise).
- **CSRF:** state-changing calls need the header `X-Metaspatial-Client`.
- **Errors:** RFC 9457 problem details.
  - 422: a domain rule failed or the ML service rejected the input.
  - 503: the ML service is unavailable.
  - 409: a conflict or duplicate.

The interactive reference is at `/api/docs` in Development.

## Demand Intelligence (`/intelligence`)

| Method & path | Permission | Notes |
|---|---|---|
| `GET /intelligence/status` | intelligence.read | ML service configured / reachable, versions, models |
| `POST /intelligence/forecasts` | intelligence.run | `{horizonDays: 7\|14\|30\|90, warehouseId?, category?, productId?, intervalLevel?, model?}` → 202, queued |
| `GET /intelligence/forecasts` | intelligence.read | Paged runs |
| `GET /intelligence/forecasts/{id}` | intelligence.read | Run with series, skipped positions, method |
| `GET /intelligence/forecasts/{id}/evaluation` | intelligence.read | Model comparison across positions |
| `GET /intelligence/forecasts/{id}/series/{seriesId}` | intelligence.read | History, forecast, backtest, scores, SHAP |

## Optimisation

| Method & path | Permission | Notes |
|---|---|---|
| `POST /intelligence/optimizations` | intelligence.run | `{kind: transfers\|procurement\|logistics, forecastRunId?, requireFullCoverage?, budget?, timeLimitSeconds? (1–60), supplierTerms?}` → 201 |
| `GET /intelligence/optimizations` | intelligence.read | Paged runs |
| `GET /intelligence/optimizations/{id}` | intelligence.read | Status, proof, gap, plans, alternatives, trips, constraints, trace |
| `POST /intelligence/optimizations/{id}/proposals` | inventory.propose | `{optionKey, note?}` → 201 proposal. 409 if the plan is already pending; 422 for advisory (logistics) runs |

## Risk simulation

| Method & path | Permission | Notes |
|---|---|---|
| `POST /intelligence/simulations` | intelligence.run | `{forecastRunId?, warehouseId?, trials (100–5000), horizonDays?, demandShockPercent?, supplierDelayDays?, proposalId? \| optimizationRunId?+optionKey?, seed?}` → 201 |
| `GET /intelligence/simulations` | intelligence.read | Paged runs |
| `GET /intelligence/simulations/{id}` | intelligence.read | Sites, positions, daily curve, method |

## Knowledge Copilot (`/knowledge`)

| Method & path | Permission | Notes |
|---|---|---|
| `POST /knowledge/documents` | knowledge.manage | multipart: `file`, `title?`, `roles?` (comma-separated role keys) → 201. 409 duplicate; 422 unsupported or empty; 503 without ML |
| `GET /knowledge/documents` | knowledge.read | Documents readable by the caller |
| `GET /knowledge/documents/{id}?from=` | knowledge.read | Metadata and up to 50 passages from `from` |
| `PUT /knowledge/documents/{id}/access` | knowledge.manage | `{roleKeys: []}`; empty means everyone with knowledge.read |
| `DELETE /knowledge/documents/{id}` | knowledge.manage | 204; passages deleted with it |
| `POST /knowledge/ask` | knowledge.read | `{question}` (3–1000 chars) → `{mode: generated\|extractive\|none, answered, answer?, model?, citations[], retrieval, notes[]}` |
| `GET /knowledge/questions` | knowledge.read | The caller's own question history |

## Governance

| Method & path | Permission | Notes |
|---|---|---|
| `GET /intelligence/models` | intelligence.read | Model registry |
| `GET /proposals/{id}/lineage` | agents.read | Predict → … → Execute stages for a proposal |

## Internal ML service (not public)

Reachable only on the compose network and `127.0.0.1`. Every route except `/health` requires `X-Internal-Token`:

- `GET /health`
- `GET /v1/info`
- `POST /v1/forecast`
- `POST /v1/optimize/{transfers|procurement|logistics}`
- `POST /v1/documents/extract` (multipart)
- `POST /v1/embed`
- `POST /v1/rerank`

The wire format is snake_case.
