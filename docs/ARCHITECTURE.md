# Architecture

## Shape

A **modular monolith**: one deployable API, one SPA, one PostgreSQL database. Business areas are separated by namespace and database schema (`tenancy`, `access`, `identity`, `audit`, `network`, `inventory`, `logistics`) so a module can be extracted later if load or team structure demands it.

```
Browser ── React SPA (Vite) ──► /api/v1 (same origin, cookie session)
                                   │
                         ASP.NET Core minimal APIs
                         ├─ WorkspaceAccessFilter  (membership + permission, fail-closed, audited)
                         ├─ Application services   (queries, admin use cases, KPI formulas)
                         └─ EF Core ──► PostgreSQL (global tenant query filters, constraints)
```

### Layers

| Project | Responsibility | Depends on |
|---|---|---|
| Domain | Entities, invariants, calculations (stock status, days of cover, trip cost, shipment progress) | — |
| Contracts | DTOs exposed by the API. Entities are never serialized. | — |
| Application | Use cases, queries, validators, `ITenantContext`, `IAppDbContext` | Domain, Contracts |
| Infrastructure | EF Core model, Identity, audit writer, seeding | Application |
| Api | Endpoints, authentication, authorization filter, middleware | Infrastructure |

## Security model

1. **Authentication** — ASP.NET Core Identity, PBKDF2 password hashing, lockout after 5 failures, HttpOnly + `SameSite=Strict` session cookie, login rate limit (per IP).
2. **CSRF** — state-changing `/api` requests must carry `X-Metaspatial-Client`. Browsers cannot add custom headers cross-origin without a CORS preflight, and no cross-origin CORS is enabled.
3. **Tenant isolation** — every workspace-scoped entity implements `IWorkspaceScoped`; `AppDbContext` applies a global query filter `WorkspaceId == current workspace`. With no workspace in context, the filter matches nothing.
4. **Authorization** — every `/workspaces/{id}` endpoint passes `WorkspaceAccessFilter`:
   - not a member → **404** (workspace IDs cannot be probed);
   - missing the endpoint's declared permission → **403**;
   - endpoint without a permission declaration → **denied** (fail closed);
   - every denial is written to the audit log.
5. **Segregation of duties** — admins cannot change their own role; the last administrator cannot be demoted; the administrator role cannot be edited (prevents lock-out); roles from other organizations cannot be assigned.
6. **Frontend checks are UX only.** Navigation and buttons hide what a role can't do, but the API re-checks every request.
7. **Installations and accounts** (`Infrastructure/Identity/AccountService`):
   - **Demo data is opt-in.** The fictional demo companies are seeded only with `Seed:Demo=true`; a production database starts empty.
   - **First-run setup.** `POST /system/setup` works only while no organization exists. It requires the setup code (`Setup:Code`, or one generated at start-up and written to the server log) and is compared in constant time. It runs inside a transaction holding a PostgreSQL advisory lock, so two simultaneous attempts cannot create two organizations. It creates the organization, a live workspace, the system roles and the first administrator.
   - **Invitations** replace sign-up.
     - An administrator (`members.manage`) creates one for an email and a role.
     - The link carries 32 random bytes; only its SHA-256 hash is stored.
     - Links expire after 7 days and work once; they can be renewed (the old link dies) or revoked.
     - On acceptance, a new person sets a password. An existing account must prove ownership with its current password (failures count towards lockout).
   - **Password reset links** are Identity reset tokens (24 h) that an administrator hands over, because no email server is assumed. They are refused for anyone who also belongs to another organization, so one organization's admin cannot take over another's account.
   - Members can be removed, but not yourself and not the last administrator.
   - Every one of these actions is audited, and the anonymous endpoints are rate-limited like sign-in.
8. **Workspace modes.**
   - `Workspace.Mode` is `Live` (new workspaces: real records, real time) or `Simulated` (the demo).
   - Clock operations on a live workspace throw a domain error (422), and the simulation host never advances one.
   - `WorkspaceContextDto.IsSimulated` drives the UI: the clock, "simulated" labels and simulation-only modules appear only in simulated workspaces.

## Data model

`organizations` → `workspaces` → `workspace_members` (user × role) ; `roles` → `role_permissions` → `permissions` ; `warehouses` → `warehouse_zones` ; `transport_lanes` ; `products` → `inventory_balances` ; `vehicles` ; `shipments` → `shipment_lines` ; `audit_events` ; `simulation.events` ; `simulation.baselines` (one per workspace) ; `simulation.disruptions` ; `simulation.checkpoints` ; `simulation.scenarios`.

Constraints enforced in PostgreSQL: unique codes per workspace, non-negative stock and lost-sales counters, `reserved ≤ on_hand`, `reorder_point ≥ safety_stock`, `eta > departure`, distinct lane endpoints. `inventory_balances` and `workspaces` use `xmin` optimistic concurrency.

## The Operations Twin

- One snapshot endpoint (`GET /network`) feeds both the 3D scene and the 2D map.
- Coordinates are real latitude/longitude, projected equirectangularly into scene units.
- Sites are procedural buildings (clad hall, sawtooth roof on the hub, rooftop plant, dock doors and canopy, office block). A glass gauge beside each one is filled to its real utilization; health rings = stockout/critical/utilization rules from `WarehouseHealth`; trucks sit at their journey progress, computed client-side from departure, ETA and the live clock.
- Interiors: storage zones become rack blocks, sized by zone capacity, filled bottom-up in proportion to zone utilization, and tinted where SKUs are below safety stock. Racks and pallets are `InstancedMesh` (2 draw calls per zone).
- Rendering is on demand (`frameloop="demand"`), so the GPU idles when nothing changes. While the simulation clock runs, a driver re-renders at ~30 fps and vehicles are positioned every frame from the interpolated clock. Labels are one DOM layer projected by a single `useFrame` hook.
- Two quality tiers (`features/twin/quality.ts`). On a real GPU the twin uses a reflective holo-table floor, studio lighting with soft shadows, bloom and vignette (`@react-three/postprocessing`), and ambient motion at display rate: light pulses along active lanes and pulsing rings on sites needing attention. On software renderers and phones it uses a matte floor with no shadows, effects or ambient motion. Reduced-motion always stops ambient motion. Override with `localStorage["twin-quality"] = "high" | "low"`.
- Trucks are tractor-trailer models in their status colour that pitch with the arc of the route. Interiors have racking (graphite uprights, crimson beams), pallets with cartons, a polished floor with aisle markings, steel columns, lit dock doors and trucks at occupied docks. Rack zones are packed in a masonry layout so one large zone cannot leave the rest of the floor empty.
- The 3D bundle (~340 KB gzipped, including post-processing) is lazy-loaded only on the twin route.

## Simulation engine

The workspace clock (`simulation_time`, `simulation_running`, `simulation_speed` on `workspaces`) is advanced by `SimulationEngine` in the Application layer.

- **What it simulates.** Customer demand at every stocking position; shipment departures (short-shipping what the origin cannot cover) and deliveries; empty return trips; standing supplier receipts at the hub (06:00 IST, order-up-to ROP + 14 days); and a nightly hub → DC linehaul (20:00 IST, one truck per lane, volume-capped, order-up-to ROP + 4 days, never taking the hub below its safety stock). Unmet demand is recorded as lost sales (`inventory_balances.lost_demand_units`).
- **Demand model.** Daily units = average daily demand × a multiplier in [0.7, 1.3] from a SplitMix64 hash of (position, IST day), × 1.15 at weekends. Within a day, demand accrues linearly over trading hours, 09:00–21:00 IST. Units are whole per day, so any split of a day yields the same total.
- **Determinism.** Time advances in intervals that end exactly at the next event (departure, ETA, vehicle return, scheduled receipt or linehaul), capped at one hour. An interval's demand is applied first, then the events at its end. The same end time therefore produces the same state whatever the step size; an integration test asserts this.
- **Running.** `SimulationHost` (a hosted service) ticks once per real second, advancing `elapsed × speed` of simulated time. It pauses any workspace that has had no hub viewer for `Simulation:AutoPauseMinutes` (default 10), so a shared demo cannot drift unattended. Clock changes are serialised per workspace by an in-process semaphore, and the workspace row's `xmin` guards against a second process.
- **Controls.** `POST /simulation/control` (`play`, `pause`, `speed`, `step`, `reset`) requires `simulation.run` and is audited. `reset` restores the baseline snapshot (stock, fleet, shipments, clock), deletes shipments and positions created during the run, and clears the event log. Speed is a preference and is kept.
- **Live updates.** `WorkspaceHub` (`/api/v1/hubs/workspace`; cookie-authenticated; the CSRF header is sent on negotiate) re-checks membership on every join. Every member receives `clock`; members with `network.read` also receive `events`. Clients interpolate the clock between pushes (at most 2.5 s ahead) and refresh data views at most every 3 s while running. A permission revoked mid-session takes effect on the next connection.

## Directives and the AI workforce

A directive is a plain-language instruction ("Prevent TV stock-outs in Coimbatore over the next 7 days within ₹5 lakh") that the workforce turns into a costed recommendation. Code lives in `Application/Directives`; records in the `directives` schema (`directives`, `agent_tasks`).

- **Understanding.** `DirectiveParser` is rule-based and deterministic. It extracts an intent (`replenish`, `surge`, `rebalance`, `assess`; rebalance > surge > action verbs > assessment), sites (codes, cities, aliases such as *kovai* and *blr*, "the hub", "all sites"), categories, SKUs (unknown codes are noted, never guessed), a horizon (default 7 days, capped at 30), a budget (₹ / rs / INR with k, lakh, crore), a demand surge (a % figure, or +25% with a note when only a surge word is used) and urgency. It returns the tokens it matched, a restatement and notes on defaults. Text with no recognisable action is rejected with the reason. `POST /directives/parse` previews this as the user types.
- **AI reading (optional).** `POST /directives/interpret` (`directives.submit`, rate-limited per user by the `ai` policy) asks `IDirectiveAssistant` for a reading. `ClaudeDirectiveAssistant` (Infrastructure/Ai, Anthropic C# SDK) sends one Messages request to `claude-opus-5-5` (effort `low`, server-side fallbacks beta enabled). The system prompt holds the rules and the workspace catalogue (site codes and cities, categories, SKUs with names) and is cached; structured outputs constrain the reply to a JSON schema whose intent and category fields are enums. The reply is a draft that is untrusted until it passes `DirectiveAiReader.Validate`:
  - unknown sites, categories and SKUs are dropped with a note;
  - the horizon is clamped to 1–30 days (7 by default);
  - the budget must be positive;
  - a surge must be +1–300% and is kept only for the surge intent (+25% by default);
  - an evidence phrase is kept only if it occurs verbatim in the text;
  - the model’s assumptions are shown as notes;
  - a missing or unknown intent makes the reading not actionable.

  The result is the same `DirectiveInterpretationDto` the parser returns, with `Source = "ai"` and the model id. Validated readings are cached for 15 minutes per (workspace, user, text), so `POST /directives` with `useAi: true` submits exactly the reading the user previewed and the model is called once. The audit entry records `source` and `model`. When no credential is configured (`DisabledDirectiveAssistant`), or the model times out, is rate-limited, refuses, runs out of tokens or returns unparseable output, the built-in reading is returned with a note giving the reason. The model never calls tools, writes data or sees anything beyond the catalogue and the text. `GET /directives/assistant` tells the UI whether the feature is on.
- **Task graph.** On submission (`POST /directives`, `directives.submit`, audited, 202) the supervisor writes a DAG: `scope → forecast → projection → logistics → procurement → finance → plan` (assess stops after `projection` and goes straight to `plan`). Each task has an agent, dependencies, a wall-clock budget (5 s) and an attempt limit (2).
- **Running.** `DirectiveRunner` (a hosted service with an in-process channel) runs one directive at a time under a system tenant context. `DirectiveExecutor` runs tasks in dependency order: each attempt is cancelled at its budget; failures retry up to the limit, except rejections (e.g. nothing matches the scope), which cannot be fixed by retrying; tasks downstream of a failure are skipped with the reason; tasks that do not apply (procurement for a rebalance) are skipped, not failed. Every state change is saved and pushed (`directive` message to members with `agents.read`) before the next one starts. Durations shown are the real measured times; nothing is delayed for effect. On start-up, queued directives are re-queued and directives interrupted mid-run are failed with a "submit again" message.
- **The agents.** *Supervisor* resolves the scope to stock positions. *Demand* forecasts daily units (average × 1.15 at weekends × surge). *Inventory* projects every position over the horizon and lists those that fall below safety stock or run out. *Logistics* proposes dedicated transfers to short DCs: hub stock above its reorder point first, then DC surplus above that DC's own needs (DC surplus only, for a rebalance), loaded onto free trucks by volume and costed per trip from lane distance, truck cost per km and tolls. *Procurement* proposes simulated spot purchases for the remaining gap (direct to the DC in 72 h at +8%). *Finance* re-runs the projection for every option and compares lost margin, spend and net benefit. *Supervisor* recommends: the most margin-protecting option within budget, or the fewest lost units when the directive is urgent; otherwise keeping the current schedule, with the reason.
- **Projection.** `SupplyProjection` is a day-by-day model of the whole network that mirrors the engine's standing policies: arrivals land, the hub's morning supplier receipt, demand (lost when stock runs out), then the nightly linehaul (one hub truck per regional lane, limited by hub stock above safety and by trucks still away on a round trip). Options are applied as changes to that same model — stock arriving at the destination, stock leaving its source, trucks away for their round trip — so every option is compared like for like. Lost units and margin are reported for the directive's positions; margin protected is measured network-wide, so an option that starves another site is charged for it (and says so in a caveat).
- **Output.** The plan (headline, rationale, options with moves, purchases and costs, risks, assumptions) is stored as JSON on the directive; each task's structured output is stored on the task. The Command page shows the live graph and timeline, each agent's output, the option comparison, and can draw the recommendation on the twin (lime rings on the sites involved, lime arcs for proposed transfers). A plan changes nothing by itself: an option runs only once it is proposed and approved (next section).

## Proposals and approvals

A proposal puts one option of a completed directive plan forward for a decision. Code lives in `Application/Proposals`. Records are in the `approvals` schema (`proposals`, `proposal_decisions`). Purchase orders created by execution are in `procurement.supplier_orders`.

- **Proposing.** `POST /directives/{id}/proposals` needs `inventory.propose` (planners and directors by default).
  - It snapshots the chosen option and every alternative as JSON, so the record still shows the competing plans if the directive is run again. Numbers run `PRP-0001`, `PRP-0002`, and so on.
  - "Keep the current schedule" and other options that change nothing cannot be proposed (422).
  - The same option cannot be pending twice (409).
- **Routing.** Any role with `approvals.decide` and an approval limit at or above the proposal's committed spend can decide. The detail view lists those roles and how many members of the workspace hold each. If no role qualifies, it says so.
- **Rules, enforced in the domain (`Proposal.CannotDecideReason`) and checked again on every request:**
  - The proposer can never decide their own proposal (segregation of duties). This holds even for a director with a high enough limit.
  - The approver's limit must cover the spend.
  - Rejecting needs a comment.
  - Only the proposer can withdraw, and only while the proposal is pending.
  - Refused decisions are audited as `Denied` and return 403 with the reason.
  - Each decision records the approver's role and limit as they were at the time.
- **Execution.** Approval and execution happen in one transaction, under the workspace's simulation lock, so the clock cannot advance halfway through. `ProposalExecutor` checks the plan again against the network as it is now:
  - source stock, net of shipments already queued from that site;
  - the lane;
  - enough free trucks at the source.

  If the check passes, it creates `Planned` shipments (one per truck, with the plan's lead time measured from the current simulated time) and supplier orders (`PO-yy-0001`). The engine then dispatches the shipments like any others. It receives the orders at their expected arrival and emits `SupplierReceipt` events.

  If the network can no longer support the plan, the proposal becomes `Failed`. It keeps the approval and the reason, and nothing is created.

  On success the proposal becomes `Executed` and a `ProposalExecuted` event is emitted. Other pending proposals from the same directive become `Superseded`.
- **Live updates.** Each change is pushed as a `proposal` message to members with `agents.read`. Clients use it to refresh approvals, the navigation count and the twin's ghosts.
- **On the twin.** `GET /proposals/previews` returns every pending proposal's routes in one call. The *Proposals* layer draws them as ghosts: faint pale-pink arcs carrying translucent trucks, and dashed rings where stock would be bought. A legend names each ghost and links to its decision. "Preview on twin" draws one proposal with the full plan overlay.
- **Resetting the simulation** removes supplier orders along with the shipments created after the baseline. Proposal records are kept as history.

## Scenario Studio

Code lives in `Application/Scenarios` and `Application/Simulation`. Records are in the `simulation` schema (`disruptions`, `checkpoints`, `scenarios`).

- **One engine, two uses.**
  - `EngineState` holds everything the loop reads and mutates: master data, balances, fleet, open shipments and orders, and used shipment numbers.
  - `EngineRun(state, disruptionWindows)` is the loop. It exposes `OnDemand`, `OnBoundary` and `ExtraBoundaries` hooks and collects events plus created balances and shipments.
  - The live clock (`SimulationEngine.AdvanceAsync`) loads tracked entities, runs the loop, adds what it created and saves.
  - A scenario builds two independent detached copies from one `CheckpointPayload` and discards them afterwards. Because both paths run the same code, an integration test checks that three live days end exactly where the control world's day 3 ends.
- **Disruption windows** are half-open `[StartsAt, EndsAt)` in simulation time. Their edges are interval boundaries, so step-size independence still holds. Each edge is handled once, at the start of the interval that begins there.
  - **Lane closure:** due departures on the lane are held (`ShipmentHeld`, announced once when due). Tonight's linehaul over it is skipped (`LinehaulHeld`). At the start of the closure, trucks already on that lane get `ETA += time until reopening` (`ShipmentDelayed`).
  - **Supplier delay:** standing receipts at the affected hub(s) are skipped (`SupplierReceiptMissed`).
  - **Demand spike:** for interval demand, a position's average is multiplied by `Π(1 + p/100)` over the active spikes that match its site and category.
- **Checkpoints** store a self-contained payload as `jsonb`:
  - every balance, with its policy;
  - vehicle states;
  - open shipments and orders in full;
  - the ids of all shipments and orders that existed;
  - live disruptions.

  Restoring runs under the simulation lock. It restores or recreates what the checkpoint holds and removes what was created later (anything whose id is unknown to the checkpoint). It also deletes later events, replaces live disruptions, resets the clock (paused), emits `CheckpointRestored` and pushes the change to clients.
- **Scenarios** run synchronously in the request: a 14-day horizon for two worlds takes under a second.
  - The start is copied under the simulation lock: either the live state now, or a checkpoint's payload.
  - Both worlds keep the disruptions already in force; the variant adds the scenario's.
  - The result is stored as `jsonb`: day-0..N snapshots per site and lane, KPIs, and up to 150 notable events per world.
  - `GET /scenarios/{id}/report.csv` exports it with formula-injection guarding.
  - `POST /scenarios/{id}/inject` applies the scenario's disruptions to the live simulation at the same offsets from the current simulation time.
- **Permissions.** Reading checkpoints, disruptions and scenarios needs `network.read`. Capturing, restoring, deleting, injecting, cancelling and running need `simulation.run`. Every change is audited.

## Procurement, logistics and finance

Code lives in `Application/Operations` (`ProcurementService`, `LogisticsService`, `FinanceService`). The sourcing arithmetic is in `Domain/Procurement/SourcingModel.cs`. Suppliers, RFQs and quotes live in the `procurement` schema (`suppliers`, `rfqs`, `rfq_quotes`); purchase orders reuse `supplier_orders`, which gained supplier, RFQ, unit price, goods and freight costs, and a promised arrival.

- **Suppliers** have categories, a lead time in days, a price index and a hidden `Reliability`. The seeder gives the demo tenant six suppliers, each with up to 12 received purchase orders from the 90 days before the simulation starts, so scorecards are meaningful from the first minute.
- **Scorecards** come from received POs. On time means received by the promised date. The rate is smoothed, `(onTime + 0.8 × 2) / (delivered + 2)`, so a short record cannot swing to 0% or 100%.
- **Quotes** are generated when an RFQ is issued, one from each supplier of the product's category:
  - unit price = standard cost × price index × (0.98–1.03), less 2% of standard at ≥ 500 units or 4% at ≥ 2,000;
  - freight = max(₹3,500, volume m³ × road km × ₹2.4), with road km = great-circle distance × 1.25;
  - lead time = days × 24 + road km / 45 km/h + 4 h handling, ± 12 h.

  The random draws are a SplitMix hash of (RFQ id, supplier id, salt), so the quotes for an RFQ are always the same.
- **Recommendation.** Each quote has a risk-adjusted cost, `landed × (1 + (1 − onTimeRate) × 0.5)`. The recommended quote is the cheapest by that measure among those that meet the need-by date (or overall if none do). The rule is shown to the buyer in words.
- **Award** runs under the simulation lock. It checks `procurement.manage` (endpoint) and that the landed total is within the awarder's approval limit (service). A refusal returns 403 and writes an audited denial. The PO's `PromisedArrival` is now + lead time. Its `ExpectedArrival`, when the engine receives it, adds a slip: none with probability = reliability, otherwise 12–72 h, from the same deterministic draws. The engine warns when a PO arrives after its promise. The API never exposes `ExpectedArrival` for open POs.
- **Dispatch** plans a `Shipment` that the engine departs like any other. Under the simulation lock it checks:
  - the lane between the two sites exists and is not closed (disrupted, or an active closure window);
  - the truck is available at the origin and not reserved by another planned shipment;
  - 1–20 lines with positive quantities, each within available stock minus units already promised to planned departures from the origin;
  - the load fits the truck's volume;
  - departure is within 0–48 h.

  ETA = departure + lane transit time. Cancelling is allowed only while the shipment is Planned or Loading, and no stock has moved by then. Both emit events (`ShipmentPlanned`, `ShipmentCancelled`), are audited and pushed to clients.
- **Finance** reads, never writes. The period is the baseline time to now. Spend counts POs placed in the period. Transport cost is `lane.TripCost(vehicle cost/km)` per departure, doubled when the truck ends away from home (empty return). Lost margin is cumulative unserved units × (price − cost). Carrying cost is 24% a year of on-hand plus in-transit value. The assumptions travel with the response and are shown on the page.
- **Resets and checkpoints.** A baseline reset deletes POs and RFQs created at or after the baseline time and keeps earlier history. Restoring a checkpoint deletes RFQs issued after it and reverts awards made after it (their POs are removed with the other later records).
- **Permissions.** `procurement.read` for suppliers, RFQs and POs; `procurement.manage` to issue, award and cancel RFQs. `logistics.read` for the overview; `logistics.manage` for dispatch options, dispatch and cancel. `finance.read` for the summary.

## Live workspaces (production roadmap, 2026-12-09/10)

A workspace is either *simulated* (demo, own clock) or *live* (real time). `WorkspaceClock` gives every service the same
answer: `IsLive`, `Now` and `CreatedAt`, and `RequireLiveAsync()` guards live-only operations.

- **Master data** (`Application/MasterData`): categories, sites (location, capacity, zones), lanes, vehicles, products,
  suppliers and stock policies, through forms or CSV. CSV imports go through `ImportRunner`: every row is validated, a dry
  run reports per-row errors, and a real import is all-or-nothing.
- **Stock ledger** (`Application/Inventory/StockLedger`): the only way stock changes in a live workspace. Each movement
  stores kind, quantity, signed delta, balance after, when it happened, when and by whom it was recorded, reference, note
  and its source (manual, import, purchase order, shipment). Receipt and transfer-in add; sale and transfer-out remove and
  may not exceed available stock; count and opening set on-hand; adjustment is signed and needs a note. Movements may be
  dated up to 730 days back, never in the future. Movements are append-only: corrections are new movements.
- **Demand rate** = units sold in the trailing 28 days ÷ days covered (from the position's first movement, 1–28). It is
  recomputed after sales and imports, and hourly by `DemandRefreshHost`. Sales history imports as zero-delta sale records,
  so it informs demand without changing stock.
- **Purchase orders** are placed (approval limit enforced, 403 and an audit entry when exceeded), received (one receipt
  movement with the PO as source) or cancelled. **Shipments** are planned, departed (transfer-out from the origin, checked
  against available stock) and delivered (transfer-in at the destination; late deliveries raise a warning event).
- **GPS** (`Application/Operations/TrackingService`, `Api/Endpoints/TrackingEndpoints`): a dispatcher's link lets the driver's phone report
  its position every 15 s. `tracking_sessions` holds the latest position per shipment, `vehicle_positions` the route driven. Each
  accepted batch is pushed as a `position` hub event to members with `network.read`. Without GPS the twin estimates from departure and ETA.
- **Forecasts.** Directives, proposals and scenarios start from the recorded state and recorded demand rates and are
  labelled as forecasts. Approving a proposal creates real open POs and planned shipments; people confirm them as goods
  move. RFQs (simulated quotes), checkpoints, injected disruptions and the simulation clock are refused with 422.
- **Finance** in a live workspace runs from the workspace's creation, excludes cancelled orders, counts one leg per trip,
  and does not measure lost margin (unmet demand is not recorded).
- **Start-up checks** (`Api/Security/StartupChecks`) refuse unsafe production configuration; see DEPLOYMENT.md.

## Architecture decision records

| # | Decision | Why |
|---|---|---|
| 1 | Modular monolith, not microservices | One team, one deployable; module boundaries via schemas keep extraction possible. |
| 2 | PostgreSQL only (no Redis yet) | Avoids infrastructure before it earns its keep; caching sits behind TanStack Query on the client and can move to Redis behind an interface. |
| 3 | Cookie sessions, not JWT in the browser | No tokens in JS-accessible storage; same-origin deployment through nginx. |
| 4 | Minimal APIs + endpoint filter for RBAC | Permission declared next to each route; the filter fails closed. |
| 5 | Global EF query filters for tenancy | Isolation by default; cross-tenant reads require an explicit `IgnoreQueryFilters()` (used only in access resolution). |
| 6 | One role per user per workspace | Simpler reasoning about approval limits and segregation of duties. |
| 7 | No Bootstrap/Tailwind; CSS Modules + design tokens + Radix primitives | Full control of the visual language with accessible, unstyled behaviour. |
| 8 | 3D twin as the primary screen; "3D AI office" dropped | Spatial data benefits from 3D; agent activity will be overlaid on the twin instead. |
| 9 | Deterministic seed (2026) and simulation clock on the workspace | Reproducible demos and tests; foundation for replay. |
| 10 | Rule-based directive parser first, pluggable LLM later | Works offline at zero cost; decisions stay deterministic and auditable. |
| 11 | Event-aligned interval stepping | Step-size-independent results without a discrete-event queue; simple to reason about and to test. |
| 12 | Reset via a JSON baseline snapshot, not event sourcing | Gives demo and what-if resets now; checkpoints, branches and replay are milestone 5 work. |
| 13 | In-process SignalR and a single simulation host | No backplane or leader election until a second instance exists; `xmin` makes a duplicate host fail safe instead of double-advancing. Scale-out needs a Redis backplane and a leased host. |
| 14 | Deliberately naive baseline replenishment | One truck per lane per night, triggered at the reorder point, blind to demand surges: the network keeps moving, but stock-outs still emerge for the decision layer to fix. |
| 15 | Auto-pause unwatched simulations | A shared clock left running at 4 h/s with nobody watching silently ruins everyone's demo state. |
| 16 | Theme in semantic tokens; now strawberry pink / crimson / lime on near-black (2026-12-09, replacing charcoal / dusty purple / gold) | User-requested palette changes are values-only edits: `--accent-*` (pink, primary), `--crimson-*` (brand depth), `--highlight-*` (lime, live and selection; renamed from `--gold-*`). Status colours are kept apart from the brand hues (mint, amber, scarlet), so healthy never reads as a highlight and critical never reads as the brand. |
| 17 | The "AI workforce" is six deterministic agents with a rule-based parser; no LLM | Plans must be explainable, reproducible and testable, and must not depend on an external key. Every figure traces to a formula shown in the UI. An LLM can later be added as an optional front end to the parser that produces the same structured requirements. |
| 18 | Directives run in-process, one at a time, through a channel-backed hosted service | Runs take milliseconds, so a queue service would add operations cost without benefit. Like the simulation host it assumes one API instance; interrupted runs are failed on restart rather than resumed, because their in-memory working state is gone. |
| 19 | Plans are evaluated with a projection that mirrors the engine's own policies, over the whole network | Options must be compared with what would actually happen otherwise. Modelling hub stock, truck round trips and source-side depletion stops a plan from looking good by quietly starving another site. A demand surge applies only to the directive's own positions. |
| 20 | Plans are recommendations; there is no approve button yet | Superseded by ADR 21 (milestone 4). At the time, showing an approve control that did nothing would have been a fake state. |
| 21 | Approval executes immediately, in the same transaction, after checking the plan again | An approved plan that waits for a later step can quietly go stale. Re-validating under the simulation lock either applies the plan exactly or records why it could not, so an "approved" proposal never claims trucks or stock that are not there. |
| 22 | A single approver whose limit covers the spend, not multi-step approval chains | It matches the seeded limits (₹5 L logistics → ₹2.5 Cr director) and keeps routing explainable. Chains can be added later as an ordered list of required roles on the proposal. |
| 23 | Proposals snapshot the option and its alternatives | A directive can be run again and produce a different plan. The decision record must show what the approver actually saw. |
| 24 | Ghost previews come from a dedicated light endpoint | The twin needs only routes for pending proposals. One small request is cheaper than fetching every proposal's detail, and it keeps the 3D layer independent of the approvals page. |
| 25 | Quality tiers for the twin instead of one fixed look | Reflections, shadows and bloom make the twin read as a real place on a GPU, but cost too much on software renderers (including headless test browsers) and phones. Detection uses the WebGL renderer string and screen width, with a local override for checking either tier. |
| 26 | Scenarios reuse the live engine on detached copies rather than a separate what-if model | A second model would drift from the live engine, and its answers would stop matching what actually happens. Running the same loop over in-memory copies makes the control world provably equal to the live future, and makes scenarios free of side effects. |
| 27 | Checkpoints are self-contained payloads, not event-sourced replays | The engine is deterministic, but proposals and injections change state between ticks. A full snapshot (with ids, to tell later creations apart) restores exactly, without replaying every command since the baseline. |
| 28 | Scenarios run synchronously and store their full result | Two worlds over 14 days take well under a second, so a job queue would add moving parts for no gain. Storing the result keeps reports reproducible even after the live network moves on. |
| 29 | Disruptions are time windows that the engine consults, not mutations of master data | Closing a lane by editing `transport_lanes` would leak into every other view and outlive a reset. Windows are scoped to a workspace's live run or a single scenario, end on their own, and are cleared by a baseline reset. |
| 30 | Supplier reliability is hidden; buyers see only the record it produces | A visible probability would make sourcing trivial and would not exist in reality. Scorecards built from delivered POs, smoothed while short, are what a buyer actually has, and the recommendation prices lateness from that record rather than from the hidden truth. |
| 31 | Quotes are generated deterministically from (RFQ, supplier) rather than stored random draws or a live random source | Reading, restoring and testing an RFQ must give the same quotes and the same delivery outcome. A hash of the ids makes the whole sourcing path reproducible without storing the draws. |
| 32 | A purchase order keeps two dates: the promise (shown) and the actual arrival (engine-only) | The engine needs to know when goods really arrive, while buyers must only see the supplier's promise until delivery. Keeping both on one row avoids a second model and makes "late" a simple comparison. |
| 33 | Manual dispatches become ordinary planned shipments | Reusing `Shipment` means the engine departs, delays, holds and delivers them exactly like linehauls and approved plans, so closures, checkpoints, scenarios and the twin all handle them without new code. |
| 34 | Claude is an optional reader in front of the deterministic workforce; its output is validated and the parser remains the fallback (amends ADR 17) | Free-form wording is where rules are weakest, and reading is the only step that benefits from a language model. Keeping the model at the input boundary, constrained to the same structured requirements and checked against the catalogue, preserves what ADR 17 protects: plans stay explainable, reproducible from the stored requirements, and testable. The app works fully without a key. Tests use a scripted fake assistant, so CI needs no credentials. |
| 35 | A new installation starts empty; demo data is opt-in, and the first organization is created by a one-time, code-protected setup (2026-12-09) | A production database must never contain fictional records, and an empty server reachable on a network must not be claimable by whoever finds it first. A setup code printed only in the operator's log (or set in configuration), plus an advisory lock, gives a single, safe bootstrap without a separate CLI. |
| 36 | People join through administrator-issued, single-use invitation links stored as hashes; no public sign-up, no email dependency (2026-12-09) | A one-company deployment should not let strangers register, and many installations have no SMTP. Links the admin shares through their own channels keep the flow working anywhere. Hashing means a database leak exposes no usable links; expiry, single use, renewal and revocation bound the risk of a forwarded link. |
| 37 | Product categories are tenant data, not an enum (2026-12-09) | A real company sells what it sells. The fixed electronics list was a demo assumption; categories now drive supplier matching and filters per organization. |
| 38 | Master data and operations share one CSV import pipeline: validate every row, dry run first, all-or-nothing commit | People fix a spreadsheet faster from a full list of row errors than from the first failure, and a half-imported file is worse than none. |
| 39 | Stock changes only through an append-only ledger in live workspaces; balances are a projection of it | Every number must be traceable to who recorded what and when. Corrections are movements (adjustment with a note, or a count), so the history is never rewritten. |
| 40 | Live demand rate is a trailing 28-day average from recorded sales, not a model | It is explainable, needs no training data and updates as sales are recorded. Forecasting models can replace it behind the same field later. |
| 41 | Plans in live workspaces are forecasts that create real, unconfirmed records; people confirm the physical events | The system cannot know a truck left or goods arrived. Approval creates open POs and planned shipments; receive / depart / deliver record what happened. Tools that rewrite time (checkpoints, injected disruptions, the clock) stay simulation-only. |
| 42 | Production refuses to start on unsafe configuration instead of warning (2026-12-10) | A warning in a log nobody reads is how demo data and placeholder passwords reach production. Failing start-up with every problem listed is cheap to fix and impossible to miss. |
| 43 | First-run setup without a code only from the machine itself; approval authority pauses for 24 h after an administrator-issued password reset; sessions re-validate every minute (2026-12-10) | The first account must be the owner's, so waiving the setup code is limited to loopback requests with a localhost Host/Origin and no proxy headers. Administrators manage access but hold no spending authority; because reset links are issued by administrators (no email), a reset link could otherwise be used to act as an approver, and the pause gives the locked-out owner time to notice. A password change keeps the current session and ends all others. Residual risk, covered by the audit trail rather than prevented: an administrator can still invite a second identity they control. |
| 44 | Showcase mode: one-click sign-in to a locked, fictional demo organization next to real ones (2026-12-10) | Visitors such as reviewers should see a populated workspace without registering. Sign-in is a dedicated endpoint limited to the seeded demo accounts whose memberships are all in the demo organization, so it can never open a real account. Because every visitor shares those accounts, `AccessService` withholds member, role, master-data and workspace management there and demo password changes are refused; operations stay usable and are simulated. It is the only form of demo data Production accepts. |
| 45 | GPS from the driver's phone through a per-trip link, not accounts or hardware (2026-12-13) | Needs no device, app or login. The link's random token is the only credential: stored as a hash, carried after `#` and sent in a header so it stays out of access logs, limited to one trip on the road, and refused once it is delivered. Nothing is recorded before the driver starts. `Permissions-Policy` allows geolocation on `/track` only. Positions older than `Tracking:RetentionDays` are deleted hourly. The limit of a web page is that sharing pauses when the phone is locked; a native app or a truck device could call the same endpoints. |
