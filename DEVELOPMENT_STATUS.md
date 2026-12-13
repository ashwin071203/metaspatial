# Development status

_Last updated: 2026-12-10 · AI expansion built and verified (see "AI expansion")_

## Completed

- **Backend foundation** — modular monolith (.NET 10), EF Core + PostgreSQL with migrations, constraints, indexes, schemas per module.
- **Identity & sessions** — ASP.NET Core Identity, cookie sessions, lockout, login rate limiting, CSRF header check, security headers, correlation IDs, structured logging (Serilog), ProblemDetails errors.
- **Multi-tenancy & RBAC** — organizations, workspaces, 7 system roles, 18 permissions, per-workspace membership, global tenant query filters, fail-closed permission filter, approval limits per role, segregation-of-duties rules, audited denials.
- **Audit trail** — sign-ins, role changes (before/after), permission edits, authorization denials.
- **Demo data** — deterministic seed (seed 2026): Chennai hub + Bengaluru/Hyderabad/Coimbatore DCs, 40 SKUs, 160 stock positions, 5 lanes with real road distances, 15 vehicles, 5 shipments (one delayed). Second tenant (Northwind) for isolation tests.
- **Design system** — tokens (strawberry pink / crimson / lime on near-black, chosen 2026-12-09, replacing charcoal / dusty purple / gold; semantic names `--accent-*`, `--crimson-*`, `--highlight-*`; status colours mint / amber / scarlet), Inter + JetBrains Mono, buttons, badges, panels, meters, skeletons, tooltips, segmented controls, toasts, empty states, reduced-motion support.
- **App shell** — collapsible permission-aware sidebar with animated indicator, breadcrumbs, global SKU search (`/` shortcut), simulation clock, workspace switcher, user menu, mobile drawer.
- **Operations Twin** — 3D network (health rings, utilization volumes, lane arcs, trucks at real journey progress), warehouse interiors (instanced racks by category, at-risk tinting, docks), 2D map alternative, layer toggles, camera presets, context panel for sites/zones/lanes/shipments, KPI strip.
- **Executive Overview** — 6 KPIs computed server-side, each with formula, explanation and drill-down link.
- **Inventory** — URL-synced filters (site, category, status), search, sorting, paging, days-of-cover bars.
- **Administration** — member role assignment, role × permission matrix with approval limits, audit viewer with before/after diff.
- **Delivery** — Dockerfiles (API non-root, nginx SPA + reverse proxy), compose profiles, Data Protection key persistence, docs.
- **Simulation engine (M2)** — deterministic, step-size-independent engine: demand by trading hours with seeded daily variation, departures with short-shipping, deliveries, empty return trips, standing hub supplier receipts, nightly hub → DC linehaul (capacity-limited), lost-sales tracking; event log; baseline capture and audited reset.
- **Live clock (M2)** — background host (1 s ticks, auto-pause after 10 min unwatched), SignalR workspace hub with membership re-check and permission-scoped event stream, clock control in the top bar (play/pause, 4 speeds, step 1 h / 1 day, reset with confirmation), live/reconnecting/offline status.
- **Live twin (M2)** — vehicles move smoothly in 3D and 2D from the interpolated clock, ~30 fps render driver only while running, live event ticker on the twin (click to focus), activity feed on the overview with "needs attention" filter, throttled refresh of KPIs and stock.
- **Directives (M3)** — rule-based parser (intent, sites and aliases, categories, SKUs, horizon, budget in ₹/lakh/crore, surge %, urgency) with a live preview as you type; unactionable text is explained, not submitted; audited submission with DIR-0001 numbering.
- **AI workforce (M3)** — six deterministic agents (supervisor, demand, inventory, logistics, procurement, finance) run as a persisted task graph with per-attempt time budgets, retries (not for rejections), skip-on-failed-dependency, restart recovery and live progress over SignalR; whole-network projection that mirrors the engine; costed options (keep schedule, dedicated trucks or DC rebalance, spot purchase) compared on lost margin, spend and net benefit; budget- and urgency-aware recommendation with rationale and assumptions.
- **Command page (M3)** — composer with interpretation chips and examples, history, live task graph and timeline (real durations, attempts, budgets), per-agent outputs, option comparison, risk table, "Run again", and "Show on twin" (lime overlay of sites and proposed transfers in 3D and 2D).
- **Proposals (M4)** — planners and directors propose any option that changes something, with a note for the approver. The option and all its competing alternatives are snapshotted. Duplicate pending proposals are refused, and each directive lists its proposals.
- **Approvals (M4)** — routed to roles whose approval limit covers the spend. Segregation of duties: nobody decides their own proposal, not even a director. Limits are enforced, rejecting needs a comment, and only the proposer can withdraw. Refusals are audited as denials, and each decision records the approver's role and limit. The Approvals page has awaiting/all lists with a "needs you" marker, a navigation count, routing, the competing plans side by side, the decision, the outcome and what was created.
- **Execution (M4)** — approval applies the plan in the same transaction, under the simulation lock. Stock, lanes and free trucks are checked again; then planned shipments (one per truck) and supplier orders are created. The engine dispatches the shipments and receives the orders. A stale plan fails cleanly with the reason and creates nothing. Other proposals from the same directive are superseded. A `ProposalExecuted` event goes to the feed, and all changes are pushed live.
- **Ghost previews (M4)** — a *Proposals* layer on the twin, in both 3D and 2D, draws every pending proposal as translucent arcs with ghost trucks, plus dashed rings where stock would be bought. A legend links each ghost to its decision, and "Preview on twin" draws one proposal with the full overlay.
- **3D and layout overhaul (2026-12-09)** — procedural buildings, trucks and racking; reflective holo-table floor; studio lighting and soft shadows; bloom; light pulses along active lanes; pulsing alert rings; automatic quality tiers. Layout fixes: pages no longer overflow on laptop-width screens (the shell main column was unbounded), the top bar condenses progressively, and the mobile twin shows a swipeable KPI row instead of a panel covering the map.
- **One engine, two uses (M5)** — the simulation loop (`EngineRun`) now runs over an `EngineState` that is either loaded live (tracked, saved) or built from a checkpoint as a detached copy (never saved). Disruption windows and observer hooks (demand, boundaries, extra stop times) are part of the loop. Fixed along the way: the engine's tie-breaking depended on database row order, which could make results differ by step size. State now loads in a stable order.
- **Disruptions (M5)** — three kinds:
  - **Lane closure** holds departures, skips the nightly linehaul over the lane, and delays trucks already on the road until the lane reopens.
  - **Supplier delay** suspends standing receipts at a hub, or at every hub.
  - **Demand spike** raises demand by +5% to +300%, optionally for one category and/or one site.

  Each disruption emits started/ended, held, delayed and missed-receipt events. You can inject disruptions into the live simulation, list them (scheduled, active, ended or cancelled), end them early, and see closed lanes broken in red on the twin. A baseline reset clears them.
- **Checkpoints and replay (M5)** — a named, self-contained snapshot of the live state, covering stock with its policy, the fleet, open shipments and orders, and live disruptions. Restoring rewinds the live simulation (paused) for everyone: work created later is removed and later events are deleted. Replaying from a checkpoint reproduces the same future, and an integration test asserts this.
- **Scenarios (M5)** — start from now or from a checkpoint, set a 1–14 day horizon and up to 8 disruptions, and the network is simulated twice: control (as is) and variant (with the disruptions). Results include:
  - KPI deltas: lost sales, fill rate, margin lost, stockouts, deliveries, and end stock including stock in transit;
  - daily per-site and per-lane snapshots;
  - notable events for each world;
  - a CSV report.

  Runs take well under a second. Scenarios are numbered SCN-0001 onwards. Their disruptions can be injected into the live simulation at the same offsets.
- **Scenario Studio page (M5)** — builder with presets (festival rush; highway washout on the lane to the most stretched DC; supplier strike), checkpoints and live-disruption panels, and a split-world 3D view (two light canvases scrubbed or replayed day by day). It also has a daily lost-sales chart (colours checked for colour-blind separation and contrast, with a crosshair tooltip and a table view), a per-site day table, side-by-side event logs, and a print layout.
- **Suppliers and scorecards (M6)** — six fictional suppliers, each with categories, a lead time, a price index and a hidden reliability. Each starts with up to 12 received purchase orders of seeded history. Scorecards show the on-time record (smoothed towards 80% while it is short), average delay when late, open POs and spend. Buyers never see reliability itself.
- **RFQs, quotes and awards (M6)** — an RFQ (product, site, units, need-by date) collects a quote at once from every supplier of the category. A quote has a unit price with volume discounts, freight by distance and volume, and a lead time. Quotes are deterministic per RFQ and supplier. The recommendation is the lowest *risk-adjusted* landed cost (lateness priced in from the scorecard) among quotes that meet the date. Awarding needs `procurement.manage` and must fit the awarder's approval limit; otherwise it is refused (403) and the denial is audited. An award places a purchase order under the simulation lock.
- **Purchase orders (M6)** — POs carry goods, freight, unit price, a promised date and their source (RFQ, proposal, history). The engine receives each PO when it really arrives: on the promised date or, by the supplier's reliability, 12–72 h later. A late arrival raises a warning in the feed. Buyers see only the promised date until then (Open, Overdue, Received, Received late), and landed cost against standard cost.
- **Logistics (M6)** — fleet (free, reserved, on the road, returning), lanes with trip cost and closures, and open and recent shipments with load share, value and trip cost. Manual dispatch plans a truck between two sites on an open lane, departing in 0–48 h. It is checked against stock not already promised to other planned departures and against truck capacity; the truck must be free at the origin. The engine departs it on schedule. Planned shipments can be cancelled before they leave. Both actions emit events, are audited and are pushed live.
- **Finance (M6)** — for the run since the baseline: procurement spend, inbound freight, landed-cost variance, transport cost (with empty return legs), lost margin, inventory and in-transit value, and carrying cost per day. Also spend by supplier and category, transport by lane, a per-site table and a landed-cost register. Every assumption is listed on the page.
- **Resets and checkpoints (M6)** — a baseline reset removes the RFQs and POs of the run but keeps the supplier history. Restoring a checkpoint removes later RFQs and reverts later awards.
- **AI directive reader (post-M6, 2026-12-09)** — optional. With an Anthropic credential, the composer shows **Read with AI**. Claude (`claude-opus-5-5`) reads the wording into the same structured requirements the parser produces. The server validates the result against the catalogue and limits, and labels it in the composer and on the directive ("AI reading · model" or "Built-in reading"). Submit reuses the reading the user saw, the audit records the source, and the parser is the fallback with the reason shown. "Run again" keeps the original reader. Per-user rate limit. Off by default; the UI says so.

## Production roadmap (started 2026-12-09)

The user asked for a production application on real data, without fake data. Decisions:
- **Stock source:** stock changes only through recorded events, in real time; plans and scenarios are forecasts from recorded history.
- **Sign-up:** first-run setup plus invitations; no public sign-up.
- **Demo company:** opt-in only.
- **Data entry:** forms and CSV import.

| Phase | Scope | Status |
|---|---|---|
| 1. Foundation | Demo seed opt-in; first-run setup with a setup code; live vs. simulated workspaces; invitations (hashed, single-use, expiring links), password reset links, self-service password change, member removal; simulation-only modules hidden in live workspaces; honest empty states | ✅ Done |
| 2. Master data | Own product categories (replacing the fixed electronics list); sites with location, capacity and zones; lanes; trucks; products; suppliers; stock policies (safety stock, reorder point); forms plus CSV import with per-row validation | ✅ Done |
| 3. Recorded operations | Stock ledger (opening stock, receipts, sales, transfers out/in, adjustments with a note, counts), every movement attributed and timestamped; purchase orders placed → received (into stock) or cancelled, within the buyer's approval limit; shipments planned → departed (stock leaves) → delivered (stock arrives); demand rate = units sold over the trailing 28 days, refreshed after sales, imports and hourly; CSV import of opening stock, sales history, sales and receipts (all-or-nothing); Procurement, Logistics and Finance shown in live workspaces (RFQs stay simulation-only because their quotes are simulated) | ✅ Done |
| 4. Forecasts | Directives, proposals and scenarios start from the recorded state and recorded demand, labelled "forecast"; an approved proposal creates real open POs and planned shipments that people then confirm (received / departed / delivered); checkpoints, injected disruptions and the simulation clock are refused in live workspaces | ✅ Done |
| 5. Hardening | Start-up refusal of unsafe production configuration (demo seed, placeholder or short DB password, missing key path, short setup code, malformed AI key); API CSP/COOP/CORP/Permissions-Policy and HSTS outside Development; nginx security headers fixed (they were dropped in locations with their own `add_header`) plus CSP, `server_tokens off`, 4 MB body limit; `scripts/backup` and `scripts/restore` (sh + ps1, verified by round trip); deployment guide rewritten | ✅ Done |

**Local environments (since phase 1).**
- **Your app:** API :5080 on `metaspatial_live` (empty, setup wizard) and web :5173.
- **Demo stack:** API :5081 on `metaspatial` with `Seed__Demo=true` and web :5174 (`npm run dev:demo`). Used by `npm run e2e`; start it with `Demo__OneClick=false` because the admin tests change roles.
- **Showcase mode (2026-12-10):** with `Seed__Demo=true` and `Demo__OneClick=true` (set in local user-secrets for :5080) the sign-in page offers "Try the demo company": one click per role, labelled "Fictional data", locked against people/role/master-data/password changes. The fresh-install stack must then be started with `Seed__Demo=false`.
- **Fresh-install stack:** API :5082 on a scratch database and web :5175 (`npm run dev:fresh`). Used by `npm run e2e:fresh`.

## GPS tracking from the driver's phone (2026-12-13)

- Live workspaces only: per-trip link, driver page at `/track`, real positions in the 3D twin, 2D map and Logistics table, route driven, 30-day retention.
- Fixed on the way: a live workspace reported its creation time as its clock, so trucks in the twin never left their origin. It now follows real time.
- Tested: 172 / 172 backend, 29 / 29 Vitest, fresh-install Playwright 2 / 2 including a simulated phone GPS. **Not tested:** a real phone on a real trip.

## AI expansion (2026-12-10)

Predict → Optimize → Simulate → Explain → Validate → Approve → Execute. Design: [docs/AI_ARCHITECTURE.md](docs/AI_ARCHITECTURE.md). Audit of the starting point: [docs/AI_EXPANSION_AUDIT.md](docs/AI_EXPANSION_AUDIT.md). Detailed test status: [docs/TESTING_AND_VERIFICATION.md](docs/TESTING_AND_VERIFICATION.md).

| Feature | Status |
|---|---|
| ML service (FastAPI, internal token, read-only container) | Built; 52 / 52 pytest pass. Runtime image verified (read-only root, uid 10001, 401 without the token); not yet run under compose with the full stack |
| Demand Intelligence (5 models, rolling-origin backtests, MAE/RMSE/WAPE/MASE, no MAPE, intervals, TreeSHAP) | Built and tested (.NET with scripted ML double, .NET against the real ML service, pytest) |
| Optimization Center (CP-SAT transfers, procurement, logistics; proof status; proposals through approvals) | Built and tested |
| Predictive twin (seeded Monte Carlo, plan on the same draws, 3D + 2D overlays) | Built and tested |
| Control Tower optimise step in directives | Built and tested (2 tests) |
| Knowledge Copilot (uploads, hybrid retrieval, reranking, role ACL, injection screening, checked citations, optional Claude) | Built and tested (17 tests, scripted and against the real ML service). Real Claude answers and PDF/DOCX uploads through the API not verified |
| Governance (decision lineage panel, model registry) | Built and tested |
| pgvector Postgres image (`db/Dockerfile`) | Built; migrations apply, `vector` 0.8.1 loads and cosine distance is correct |

## Next

All five roadmap phases are done. Candidates: partial PO receipts and customer returns; lost-margin measurement in live workspaces (needs recorded stock-out demand); live RFQs with real supplier quotes; scheduled backups and monitoring/alerting; budgets per cost centre; a backplane for multi-instance hosting (see Known issues).

## Build status

| Check | Result |
|---|---|
| `dotnet build` | ✅ 0 errors |
| `npm run build` (tsc + vite) | ✅ |
| `docker compose --profile app build` + `up` | ✅ 2026-12-10, Production mode: start-up checks pass; security headers verified through nginx (one CSP per response; API `default-src 'none'`); built SPA and 3D twin load under the CSP with no violations. Earlier: health, SPA routes, login, session, CSRF, hub negotiate and WebSocket upgrade verified on :8088 |

## Test status

| Suite | Result |
|---|---|
| Backend unit + integration (`dotnet test`, Testcontainers PostgreSQL) | ✅ 172 / 172 (2026-12-13). `ScenarioTests.The_control_world_matches…` failed once and passed on rerun — timing-sensitive |
| Frontend unit (`npm test`, Vitest) | ✅ 24 / 24 (2026-12-10) |
| Backup / restore scripts | ✅ sh and ps1 round trips into a scratch database; per-table row counts identical for the live and demo databases |
| End-to-end, demo stack (`npm run e2e`, Playwright + Chrome) | ✅ 22 / 22 (2026-12-10; suite resets the demo simulation before and after) |
| End-to-end, fresh install (`npm run e2e:fresh`) | ✅ 2 / 2 (2026-12-13): (1) setup → live empty twin → invite → accept → reset link → password change → remove member; (2) master data by CSV → invitations → opening stock → sale → PO placed and received → shipment planned, departed, delivered → ledger and positions checked. Needs a dropped scratch database before each run |

## Known issues / limitations

- **Live workspaces.** A new installation creates a *live* workspace with no data; stock changes only through recorded movements. Limits: purchase orders are received in full (no partial receipts or returns); RFQs are simulation-only (their quotes are simulated); lost margin from stock-outs is not measured (unmet demand is not recorded); checkpoints, injected disruptions and the simulation clock are refused; a recorded movement cannot be edited or deleted, only corrected by an adjustment or count. Currency is INR only.
- **Production start-up checks** refuse the demo seed in `Production`. Local container demos must set `APP_ENVIRONMENT=Staging`.
- **Account security (2026-12-10).** Setup without a code works only from the server machine itself. After an administrator-issued password reset, the member cannot approve or commit spend for 24 hours. Password changes and resets end other sessions within a minute. Residual risk: an administrator could invite a second identity they control; the audit trail records every invitation and role change.
- Backups are scripts you run (`scripts/backup.*`); nothing schedules them.
- **Windows: run Vitest from an upper-case drive path** (`C:\…`). If the shell's working directory is `c:\…`, Node loads two copies of `vitest` and every test fails with `Cannot read properties of undefined (reading 'config')`.
- **Real photography not yet integrated.** Sourcing images automatically from Unsplash/Pexels needs either an official API key or manually chosen images (licence + attribution recorded). The current UI uses designed visuals only; no image URLs are fabricated.
- Warehouse capacities reflect the electronics allocation of each site (hundreds of m³), not whole buildings.
- The simulation host assumes a single API instance (see ADR 13). Scale-out needs a SignalR backplane and a leased host.
- Regional DCs are replenished only by the naive nightly linehaul (by design, ADR 14), plus whatever approved proposals send.
- A role or permission revoked mid-session applies to the live stream on the next connection; REST calls are re-checked immediately.
- Software-rendered (SwiftShader) headless captures once showed a blank 3D frame while the clock ran; it did not reproduce in four later captures or on a GPU.
- Main JS chunk is ~200 KB gzipped; can be reduced with `LazyMotion` and router-level splitting of Radix.
- Login rate limiting is per client IP; behind a proxy it relies on `ReverseProxy__Enabled`.
- API container logs a harmless `libgssapi_krb5.so.2` notice at startup (Npgsql probing for Kerberos, which is not used).
- One intentional lint warning remains: the roles matrix syncs its editable draft from server data in an effect.
- Because the hub receives supplier stock every morning and the linehaul refills DCs nightly, the simulated network absorbs most surges by dipping into safety stock rather than losing demand; plans then correctly recommend keeping the schedule and say so. Coimbatore at the baseline (under 3 days of TV/phone cover) is the clearest case where dedicated trucks pay off.
- The directive runner, like the simulation host, assumes a single API instance (ADR 18).
- Main JS chunk grew to ~220 KB gzipped with the live directive wiring (Command page itself is lazy-loaded, 8 KB).
- The twin chunk is ~340 KB gzipped after adding post-processing. It is lazy-loaded, but it could be split further, for example by loading effects only on the high tier.
- Resetting the simulation keeps proposal records. A proposal left pending across a reset was planned against a different network; if approved, it is checked again and either runs or fails with the reason.
- Pending proposals for different directives that compete for the same trucks or stock are not superseded by each other. Whichever is approved second is checked against what is left.
- One approver per proposal (ADR 22); there are no multi-step approval chains yet.
- Restoring a checkpoint removes shipments and purchase orders created after it, but keeps proposal and directive records as history. A proposal executed after the checkpoint therefore still shows as executed.
- Ending a lane closure early reopens the lane for departures, but trucks already delayed keep the ETA they were given when the closure started.
- A supplier delay affects standing hub receipts only; spot purchase orders from approved proposals still arrive on time.
- Two 3D canvases share the GPU in the split-world view. They use the light rendering path (no shadows, reflections or bloom) regardless of the quality tier.
- 3D camera (fixed 2026-12-09): scrolling or dragging could previously carry the camera off the floor (the table rim cut across the view, or the interior showed empty yard), and site labels drew over the toolbar. Zoom-out is now capped (network 52 units; interior 1.6× its framing distance), panning is bounded to the sites or the building floor, the floor and yard are sized so the camera cannot leave them, and labels sit beneath the overlays.
- The AI reader has not been exercised against the live Anthropic API on this machine (no credential). It compiles against Anthropic SDK 13.18.0 and is covered by tests through a fake model; verify one real reading after adding a key.
- Under load, the 3D twin E2E once failed to find the WebGL canvas within its timeout; it passed on rerun.
- **Fixed 2026-12-10: the twin lost its 3D view.** The page probed WebGL support by creating a new context on every render (9 on load, ~30 after walking into a site). Chrome caps live contexts and drops the oldest, which was the twin itself; the effects layer then crashed on the dead context ("Cannot read properties of null (reading 'alpha')"). The probe now runs once and releases its context (2 contexts in total), effects skip a lost context and can no longer crash the page, and a "Reload 3D view" prompt appears if the browser does not restore a lost context. This is the likely cause of the blank-frame and missing-canvas entries above.

## Required external configuration

| Item | Needed for | Status |
|---|---|---|
| `.env` with `POSTGRES_PASSWORD` | Everything | Created locally (not committed) |
| `SETUP_CODE` / `Setup__Code` (optional) | First-run setup | If not set, the API generates one and prints it in its log while no organization exists |
| `DEMO_SEED=true` + `DEMO_PASSWORD` (optional) | Demo company with simulated data | Off by default; for local demos and the demo E2E suite only, never production |
| Unsplash or Pexels API key | Editorial photography | Not provided |
| `ANTHROPIC_API_KEY` (optional; or `ant auth login` + `Ai__Enabled=true`) | "Read with AI" on the Command page | Not provided. The feature is off and the UI says so; the built-in parser is used (ADR 17, ADR 34). Never committed. |
