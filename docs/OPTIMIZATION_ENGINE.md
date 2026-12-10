# Optimization Engine

Mixed-integer optimisation with **OR-Tools CP-SAT** in the internal ML service (`ml/app/optimization/`). It is driven from
**Operate → Optimization Center** or the API.
- **Money** is modelled in paise and **volume** in litres, so the model is integer and exact.
- **Inputs** are built from records: balances, the chosen forecast (or average daily demand), inbound shipments and open POs,
  free trucks, lanes, and suppliers with their terms.

| Kind | Decision | Objective | Result |
|---|---|---|---|
| **Transfers** | Units per product per lane; which free trucks to dispatch | Transport cost + lost margin on unmet need | Proposable plan |
| **Procurement** | Units per needed product per supplier | Purchase premium over standard cost + reliability risk + ordering cost + holding cost on MOQ overbuy + lost margin | Proposable plan |
| **Logistics** | Assign transport requests to trucks on direct lanes, consolidating | Trip cost + penalty per unassigned request | **Advisory** (not multi-stop routing) |

## Hard constraints (never relaxed)

**Transfers:**
- A source sends at most its surplus: available stock minus its own safety stock and forecast, net of inbound. Stock never
  goes negative.
- A destination receives at most its need, and at most its free volume.
- The load on a lane fits the trucks dispatched on it. Each truck makes one trip, from where it stands.
- A lane is used only if its transit time lands within the horizon. Closed lanes are excluded.
- Lanes are stored once but usable in both directions, so the solver also gets the reverse arc (id suffix `-r`).

**Procurement:**
- Category match, and a lead time no later than the need-by day (lead time + review period).
- Minimum order quantity: zero or ≥ MOQ.
- Supplier capacity.
- Budget, when given.

**Logistics:**
- Truck at the origin, volume capacity, ready times, and delivery deadlines.

**Full coverage (optional):** "Require full coverage" makes every need a hard constraint. If that cannot be met, the run is
**INFEASIBLE** with a diagnosis (for example *"MDU-DC needs 50 TV-55 but no lane reaches it from a site with surplus"*).
Without the option, the default plan may leave need uncovered when covering it costs more than the margin it protects. A
labelled "full coverage" alternative is then computed separately for comparison.

## Proof and honesty

- `status` is the solver's own: OPTIMAL, FEASIBLE, INFEASIBLE, MODEL_INVALID or UNKNOWN. **"Proven optimal" appears only for
  OPTIMAL.** This is enforced by:
  - `OptimizationRun.Complete` (domain guard);
  - a database check constraint.
- FEASIBLE runs show the relative gap between the objective and the best bound.
- Each run stores:
  - the exact input JSON and its SHA-256 fingerprint;
  - the full solver response;
  - the constraints and their counts, and the binding constraints;
  - assumptions, the do-nothing baseline and expected savings.

## Approvals

Transfer and procurement plans are converted into the same `PlanOption` shape directive plans use, and proposed with
`POST /intelligence/optimizations/{id}/proposals` (`inventory.propose`). From there the normal rules apply:
- the proposer cannot approve their own plan;
- approval limits and cooling-off;
- a duplicate pending proposal for the same run gets **409**;
- at execution the executor re-checks stock, free trucks (assigning the largest free first) and suppliers.

Procurement orders keep the chosen supplier.

## Control Tower integration

When the ML service is configured, directives get an **optimise** step. See [AI_CONTROL_TOWER](AI_CONTROL_TOWER.md).

## Limits

- Each truck makes one trip; logistics assigns direct lanes only (no multi-stop routing).
- Solver time limit: 1–60 s (default 10).
- Demand is the point forecast. Uncertainty is assessed by [PREDICTIVE_DIGITAL_TWIN](PREDICTIVE_DIGITAL_TWIN.md), not inside
  the optimiser.
