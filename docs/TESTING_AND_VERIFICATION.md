# Testing and verification (AI expansion)

Status as of 2026-12-10. "Verified" means the test ran and passed here; nothing below is claimed without a run.

## Suites

| Suite | Command | Needs | Last result |
|---|---|---|---|
| Backend (.NET, xUnit + Testcontainers) | `dotnet test` | Docker | **170 / 170 passed** (131 baseline + 7 forecast + 6 optimisation + 7 risk simulation + 2 Control Tower + 17 Knowledge Copilot; lineage and registry assertions are inside `OptimizationTests`). One full run showed a single failure in the pre-existing `ScenarioTests.The_control_world_matches…` (`LostUnits` bound); it passed in isolation twice and in the full rerun, so it is recorded as timing-sensitive, not fixed |
| ML service (pytest) | `docker build --target test ml` or the bind-mount command below | Docker | **52 / 52 passed** (including a regression test for logistics requests without a value) |
| Web unit (Vitest) | `cd web && npx vitest run` | — | **24 / 24 passed** |
| Web type check / build | `cd web && npx tsc -b && npm run build` | — | Pass |
| Web lint | `cd web && npm run lint` | — | No errors; warnings only, all in files that predate this work |
| Against the real ML service | `ML_TEST_URL=http://127.0.0.1:8091 ML_TEST_TOKEN=… dotnet test --filter "DemandIntelligence\|Optimization\|ControlTower\|Knowledge\|RiskSimulation"` | Docker, ML runtime container | **39 / 39 passed** after fixing the two bugs below (first run: 36 / 39) |
| Migrations on both database images | `dotnet ef database update` against scratch containers | Docker | **Pass**: on `metaspatial-postgres:17-pgvector` the `vector` extension (0.8.1) is created and `<=>` returns correct cosine distances; on plain `postgres:17-alpine` the migration skips the extension and still creates the knowledge schema and `search_vector` |

### Bugs found by these runs (fixed)

- **Upload returned 500**: `KnowledgeService.UploadAsync` read the buffer length after the extractor had disposed the stream. It now works from a byte array.
- **Logistics returned 500 through the API**: the .NET client sends `value: null` explicitly, and `logistics.py` treated a present-but-null value as a number. Fixed, with an API-level pytest regression test.
- Two knowledge tests assumed the scripted chunker's paragraph splitting; their assertions now hold for the real chunker too (no assertion was loosened to pass).

ML tests without rebuilding the image (from the repo root):

```bash
MSYS_NO_PATHCONV=1 docker run --rm -v "$PWD/ml/app:/srv/app:ro" -v "$PWD/ml/tests:/srv/tests:ro" metaspatial-ml:test python -m pytest -q tests
```

## What the tests cover

- **Forecasting** (`ml/tests/test_forecast.py`, `DemandIntelligenceTests`):
  - no leakage: each fold trains only on data before its origin;
  - metric definitions, including the absence of MAPE;
  - fold planning, selection by WAPE and intervals from residuals;
  - insufficient-history handling;
  - the queued run lifecycle, permissions, ML outage (503, audited) and isolation.
- **Optimisation** (`test_optimization.py`, `OptimizationTests`):
  - surplus and capacity constraints, and infeasibility diagnosis with full coverage;
  - proof status;
  - MOQ, capacity and budget in procurement; logistics deadlines;
  - proposal → segregation of duties → approval → execution, with the supplier kept on the purchase order;
  - logistics is advisory; the duplicate pending check (409);
  - the domain guard against claiming "optimal" without OPTIMAL;
  - decision lineage before and after execution, and model-registry entries.
- **Risk simulation** (`RiskSimulationTests`):
  - the same seed gives identical results;
  - the plan is evaluated on the same draws (the as-is side is unchanged);
  - validation and permissions;
  - normal-quantile accuracy.
- **Control Tower** (`ControlTowerTests`):
  - the optimise step precedes finance, and its plan is costed;
  - an outage leaves the directive completed with "Optimiser not used".
- **Knowledge Copilot** (`KnowledgeTests`, 17 cases):
  - upload permissions, duplicates (409), unsupported types and unknown roles;
  - extractive answers without a model; relevance floor ("none");
  - per-user history;
  - role restriction hides documents from retrieval, listing and detail until shared; deletion removes passages;
  - model answers: citations checked, an invalid citation discards the answer, "not answerable", model unavailable;
  - injected passages withheld from the model;
  - keyword-only fallback when embeddings fail;
  - exact scan ranks identically to pgvector; search is bound to the workspace;
  - unit tests for the injection detector, answer validation and embedding dimensions.

## Not verified

- **The full compose stack with the ML profile** (`docker compose --profile ml up`). Each piece was verified on its own: the ML runtime image ran
  with a read-only root as uid 10001 and rejected requests without the token (401); the pgvector image built and migrated. The integration
  tests use `pgvector/pgvector:pg17`, not the custom image.
- **Copilot extraction of real PDF and DOCX files** end to end through the API. The ML extraction functions are unit-tested in
  `ml/tests`.
- **Answer quality with a real language model**: no API key was available; the model path is tested with a scripted writer.
- **Browser end-to-end** (Playwright) for the new pages.
