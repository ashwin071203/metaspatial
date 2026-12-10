# AI governance and explainability

## Decision lifecycle (reuses approvals)

There is one path from an AI output to a change in the business: **a proposal**. Directive plans and optimisation plans both
become proposals, and the same rules apply to every proposal, whatever produced it:
- **Segregation of duties:** the proposer cannot approve their own plan.
- **Approval limits:** a decider's role must cover the plan's cost.
- **Cooling-off:** where configured.
- **Optimistic concurrency:** a stale decision is rejected.
- **Re-validation at execution:** stock, free trucks and suppliers are checked again against current records. A stale plan is
  marked *Failed*, with the reason, and changes nothing.

**Decision lineage:** `GET /proposals/{id}/lineage`, shown as the **Decision lineage** panel in Approvals. It assembles the
lifecycle from the stored records:

| Stage | Source record | Shows |
|---|---|---|
| Predict | Forecast run, or the directive's projection | Run number, horizon, input fingerprint |
| Optimize | Optimisation run, or directive option | Solver status; "proven optimal" only for OPTIMAL, else the gap |
| Simulate | Latest Monte Carlo run on this proposal or plan | At-risk positions and expected lost units, as is → with plan; or "Not simulated" |
| Explain | Solver explanation or plan headline | Text |
| Validate | Proposal status after execution | Re-validated, failed (with reason), or pending |
| Approve | Approval decisions | Who decided, their role and limit, and the note |
| Execute | Proposal outcome | What was created, or why nothing was |

Each stage has a status: done, pending, skipped or failed. Nothing in the lineage is inferred beyond what the records hold.

## Explainability

- **Forecasts:**
  - per-position model choice with the reason (lowest backtest WAPE);
  - every candidate model's MAE / RMSE / WAPE / MASE / bias;
  - exact TreeSHAP feature contributions for XGBoost;
  - weekly-pattern test and unusual days.
- **Optimisation:**
  - objective description, constraints (with counts), binding constraints, assumptions;
  - do-nothing baseline and expected savings;
  - infeasibility diagnosis.
- **Simulation:** the full method list (distributions, delay sampling, seed, Monte Carlo margin).
- **Copilot:**
  - retrieval method;
  - per-passage keyword rank, similarity and rerank score;
  - which passages were cited, and which were withheld from the model and why.
- **Directives:** the interpretation with quoted evidence, and every agent task's output, attempts and timings.

## Model registry

`governance.model_versions` is global: it describes code, not tenant data. A row is registered the first time a model version
produces a stored result, and touched on each later use:

| Kind | Key examples |
|---|---|
| forecast | `seasonal_naive`, `moving_average`, `weekday_profile`, `gradient_boosting`, `xgboost` (with the service version) |
| optimizer | `ortools-cpsat-transfers`, `ortools-cpsat-procurement`, `ortools-cpsat-logistics` (with the ML service version) |
| simulation | `monte-carlo-risk` |
| embedding | `embedding:BAAI/bge-small-en-v1.5` (the version column holds the dimensions) |
| llm | `llm:<model id>`, when a language model wrote a copilot answer |

Read it with `GET /intelligence/models` (`intelligence.read`).

## Audit

Every AI action is audited with its inputs' fingerprint where applicable:
- `forecast.*`, `optimization.run`, `simulation.montecarlo`;
- `knowledge.upload|restrict|delete|ask`;
- directive and proposal events.

Failures are audited too, for example a failed optimisation run when the ML service is down.

## Data protection

- **ML service:** runs locally. Documents and embeddings never leave the deployment.
- **Language model (optional, off by default):** when one is configured, only the question and the selected unflagged
  passages (copilot) or the directive text and catalogue (directives) are sent to it.
- **Secrets:** API keys come from the environment or user secrets, never from files in the repository.
