# METASPATIAL

Supply chain operations platform with a 3D digital twin. See your distribution network in 3D, plan in plain language, and approve every decision before it happens.

> **Your data, not demo data.** A new installation starts empty and is set up through a first-run wizard. A fictional demo company (an electronics distributor with a simulated clock) exists only when you explicitly turn it on (`Seed__Demo=true`), for demos and automated tests.
>
> **Showcase mode** (`Seed__Demo=true` plus `Demo__OneClick=true`): the sign-in page also shows **Try the demo company**, labelled *Fictional data*, with one button per role, so a visitor can explore a populated workspace without registering. The demo's people, roles and master data are read-only so every visitor gets the same demo, and real organizations on the same server are unaffected.
>
> **Two kinds of workspace.** A new installation creates a **live** workspace: real time, no data until you add it, and stock that changes only when someone records a movement. The optional **demo** company runs on a simulation clock with fictional data. Plans, proposals and scenarios work in both; in a live workspace they are forecasts from recorded history.

## Prerequisites

- .NET SDK 10+ (the repo pins via `global.json`; SDK 11 builds the `net10.0` targets)
- Node.js 22+ and npm
- Docker Desktop

## Quick start (local development)

```bash
# 1. Configuration — choose your own values
cp .env.example .env            # edit POSTGRES_PASSWORD (DEMO_PASSWORD only matters for the demo stack)

# 2. Database
docker compose up -d            # PostgreSQL on 127.0.0.1:5442

# 3. API secrets (development only, stored outside the repo)
cd src/Metaspatial.Api
dotnet user-secrets set "ConnectionStrings:Metaspatial" "Host=localhost;Port=5442;Database=metaspatial_live;Username=metaspatial;Password=<POSTGRES_PASSWORD>"

# 4. API (creates and migrates the database on first start in Development)
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls http://localhost:5080

# 5. Web app (new terminal)
cd web && npm install && npm run dev   # http://localhost:5173
```

### First-run setup

On an empty database the sign-in page sends you to **Set up your organization**. Enter:

- the **setup code**, which the API prints in its log at start-up (`No organization exists yet … Setup code: XXXX-XXXX-XXXX`), or the value you configured as `Setup__Code` / `SETUP_CODE`; In local development (`ASPNETCORE_ENVIRONMENT=Development`) the code is not asked for (`Setup:RequireCode=false` in `appsettings.Development.json`); everywhere else it is, and Production refuses to start with it turned off.
- your organization name;
- the name of the first workspace;
- your name, work email and password.

Setup creates the organization, the workspace, the seven system roles and your administrator account, then signs you in. It works once only: after that the endpoint refuses (409), and the code is useless.

The code means whoever reaches a fresh server first cannot claim it. Keep the API log private until setup is done.

### Adding people

There is no public sign-up and no email server is needed. In **Members & Roles**, an administrator chooses **Invite someone** (email, name, role) and gets a one-time link to send privately. The person opens it, sets a password and joins with that role. Links:

- expire after 7 days;
- work once;
- can be renewed (the old link stops working) or withdrawn;
- are stored only as a SHA-256 hash.

Someone who already has an account confirms with their existing password instead.

Administrators can also create a one-time **password reset link** for a member (valid 24 hours) and remove members. Everyone can change their own password from the account menu. All of these actions are audited.

### Demo stack (optional, used by the browser tests)

The fictional demo company lives in its own database and runs next to your app:

```bash
# API on :5081 against the demo database, with the demo seed on
cd src/Metaspatial.Api
ConnectionStrings__Metaspatial="Host=localhost;Port=5442;Database=metaspatial;Username=metaspatial;Password=<POSTGRES_PASSWORD>" \
Seed__Demo=true Seed__DemoPassword="<DEMO_PASSWORD>" ASPNETCORE_ENVIRONMENT=Development \
dotnet run --no-launch-profile --urls http://localhost:5081

cd web && npm run dev:demo           # http://localhost:5174, talks to :5081
```

Sign in there with a demo account shown on the login page and your `DEMO_PASSWORD`.

| Account | Role |
|---|---|
| director@southern.example | Operations Director |
| planner@southern.example | Supply Chain Planner |
| procurement@southern.example | Procurement Manager |
| logistics@southern.example | Logistics Manager |
| finance@southern.example | Finance Manager |
| viewer@southern.example | Viewer |
| admin@southern.example | Workspace Administrator |
| admin@northwind.example | Admin of a **different** organization (for isolation testing) |

## Running a live workspace

After first-run setup, as the administrator:

1. **Master data** — add categories, sites, lanes, vehicles, products, suppliers and stock policies, with forms or CSV. Each tab offers a template; **Check file** lists every row error before anything is saved, and an import is all-or-nothing.
2. **Members & Roles** — invite the people who record operations (procurement, logistics, warehouse staff).
3. **Inventory → Import CSV** — import *opening stock* and, if you have it, *sales history* (used for demand rates without changing stock).

Then day to day:

- **Inventory → Record movement**: receipts, sales, adjustments (with a reason) and stock counts. **Ledger** shows every movement with who recorded it. Demand rates are the trailing 28 days of recorded sales.
- **Procurement → New purchase order**: within your approval limit. **Receive into stock** when goods arrive, or cancel.
- **Logistics → Dispatch**: plan a truck, then mark it **Departed** (stock leaves the origin) and **Delivered** (stock arrives).
- **Command / Approvals / Scenarios**: plans start from the recorded state. An approved plan creates open POs and planned shipments that you confirm as above.
- **Finance**: spend, freight and transport since the workspace was created.

Back up with `scripts/backup.sh` / `scripts\backup.ps1` (see [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md#backup-and-restore)).

## Full stack in containers

```bash
docker compose --profile app up -d --build
# → http://localhost:8088   (nginx serves the SPA and proxies /api to the API)
```

The API applies migrations on start (`Database__MigrateOnStartup=true`); the database starts empty and you complete first-run setup in the browser (the setup code is in `docker compose logs api`, or set `SETUP_CODE` in `.env`). Production refuses to start with the demo seed, a placeholder database password or other unsafe settings (listed in the log); for a local demo set `APP_ENVIRONMENT=Staging`, `DEMO_SEED=true` and `DEMO_PASSWORD` in `.env`. For a managed production database, turn that off and run migrations as a release step (see [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md)).

## Running the simulation (demo workspace)

Only the demo workspace has a simulation clock; live workspaces follow real time and the clock controls are hidden there. Users with the `simulation.run` permission (planner, logistics manager and director by default) control the clock from the top bar: run or pause, choose a speed (1 min/s to 4 h/s), step by an hour or a day, or reset to the seeded baseline. Every member sees the clock and live updates; members with `network.read` also see the activity feed and the moving vehicles.

| Setting | Default | Purpose |
|---|---|---|
| `Simulation__HostEnabled` | `true` | Run the background clock. Tests turn it off and step explicitly. |
| `Simulation__AutoPauseMinutes` | `10` | Pause a running workspace after this long with nobody viewing it. |

## Directing the AI workforce

Open **Command** in the sidebar. Directors can submit directives (the `directives.submit` permission; admins can grant it to other roles in the roles matrix); every role with `agents.read` can review them. Write what you want in plain language, for example:

- *Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh*
- *Prepare for a 40% demand surge on laptops across the network for the next 2 weeks*
- *Rebalance smartphone stock between the DCs for 10 days*
- *Assess stock-out risk at every site for the next 5 days*

Chips show how the text was understood before you send it. Six deterministic agents then scope, forecast, project, plan transfers, source the gap and cost the options; each step's timing, attempts and output are recorded. The recommendation can be drawn on the twin. A plan changes nothing on its own; see below.

### Reading directives with Claude (optional)

By default, directives are read by the built-in rule-based parser. That covers the phrasings above, but it misses wording like *"Kovai can't run dry on phones before Pongal, keep it under 2 lakh"*. With Anthropic credentials configured, a **Read with AI** button appears in the composer. Claude (`claude-opus-5-5`) turns the text into the same structured requirements the parser produces. The server then checks the result before it is shown:

- unknown sites, SKUs and categories are dropped;
- the horizon, budget and surge are clamped to the parser's limits;
- highlighted phrases must appear in the text.

The reading is labelled **AI reading** with the model name, and anything dropped or assumed is listed under it. Sending it submits exactly that reading, and the audit log records which reader was used. The agents, plans and approvals do not change: the model only reads the text and never acts. If the model is unavailable, the built-in reading is used and the reason is shown.

To enable it, give the API a credential (it is never stored in the repo):

```bash
ant auth login                    # or set ANTHROPIC_API_KEY
# With `ant auth login`, also set Ai__Enabled=true so the API turns the feature on.
cd src/Metaspatial.Api && dotnet user-secrets set "ANTHROPIC_API_KEY" "<your key>"   # alternative to the env var
```

For containers, put `ANTHROPIC_API_KEY` in `.env`.

If you also use Claude Code and it warns that its own `/login` is expiring or has ended, run `/login` there first. Otherwise Claude Code can switch to the `ant auth login` sign-in without asking, which sends the conversation to that Console organization and bills it there.

Settings (section `Ai`):

| Setting | Default |
|---|---|
| `Model` | `claude-opus-5-5` |
| `Effort` | `low` |
| `TimeoutSeconds` | `45` |
| `RateLimiting:AiPerMinute` | `10` per user |

Each reading is one request of roughly 2–3k input tokens (the catalogue part of the prompt is cached) and a few hundred output tokens. Readings are cached for 15 minutes per user and text, so preview and submit cost one call.

## Approving a plan

Under each option that changes something, a planner or director can choose **Propose**, add a note and send it for approval. The proposal goes to **Approvals**, routed to the roles whose approval limit covers its spend. With the demo roles:

| Role | Approval limit |
|---|---|
| Logistics Manager | ₹5 L |
| Procurement Manager | ₹15 L |
| Finance Manager | ₹50 L |
| Operations Director | ₹2.5 Cr |

Nobody can approve their own proposal. To try it, sign in as `planner@southern.example`, propose the Coimbatore plan, then sign in as `logistics@southern.example` to approve it. The sidebar shows how many proposals are waiting on you.

While a proposal is pending, the twin's **Proposals** layer draws it as a ghost. Approving applies the plan at once: the trucks are scheduled and any purchase orders are placed, and the simulation carries them out as the clock runs. If stock or trucks are no longer available, the approval is recorded but marked as not executed, with the reason.

## Asking "what if?"

Open **Scenario Studio**. Pick a preset (*Festival rush*, *Highway washout*, *Supplier strike*) or add your own disruptions, then choose **Run scenario**. Each disruption is a lane closure, a supplier delay or a demand spike, timed in hours from the start.

The network is copied and simulated twice over the horizon: once as is (control) and once with your disruptions. The live simulation is not touched.

The results show:

- what changed in lost sales, fill rate, margin, stockouts and deliveries;
- the two worlds side by side in 3D, day by day (scrub or press play);
- a daily lost-sales chart, the sites on any day, and each world's notable events.

**CSV** downloads the report and **Print** gives a paper version.

**Checkpoints** save the live simulation at a moment. You can rewind the live run to a checkpoint and replay from there, or start a scenario from one. **Inject live** applies a scenario's disruptions to the running simulation; they appear under *Live disruptions* and as broken red lanes on the twin. A reset to the baseline clears them.

Viewers can read every result; planners, logistics, finance and directors can run and inject.

## Buying, moving and costing

**Procurement** (sign in as `procurement@southern.example`). Choose a site, a product and a quantity, then **Issue RFQ**. Every supplier of that category quotes at once. The quote table compares goods, freight, landed total, promised date and each supplier's on-time record. The recommended quote is the cheapest once lateness is priced in, among those that meet your date. **Award** places a purchase order, if the total fits your approval limit (₹15 L for a Procurement Manager). The order arrives as the clock runs, on the promised date or later, depending on the supplier. *Suppliers* shows the scorecards; *Purchase orders* shows what is open, overdue or received.

**Logistics** (sign in as `logistics@southern.example`). See the fleet, lanes and shipments. To dispatch a truck, pick the origin, destination, a free truck, a departure time and the products. The form shows what is free to ship and how full the truck is. The simulation departs it on time if the lane is open. A planned shipment can be cancelled until it leaves.

**Finance** (sign in as `finance@southern.example` or `director@southern.example`) shows what the run has cost since the baseline: purchases, freight, trucking, margin lost to stock-outs and the cost of holding stock. The page lists how each figure is calculated.

## Tests

```bash
dotnet test                       # domain + API integration tests (Testcontainers spins up PostgreSQL)
cd web && npm test                # unit tests (Vitest)
cd web && npm run e2e             # browser tests against the DEMO stack (API :5081 with Seed__Demo=true + npm run dev:demo);
                                  # pauses and resets the demo simulation before and after the run
cd web && npm run e2e:fresh       # first-run journey against an EMPTY throwaway install: API :5082 on a scratch database
                                  # with Setup__Code=<code> and Setup__RequireCode=true, npm run dev:fresh, and E2E_SETUP_CODE=<code>. Never point it at real data.
```

## API documentation

In Development, interactive docs are at **http://localhost:5080/api/docs** (OpenAPI document at `/openapi/v1.json`).

## Repository layout

```
src/
  Metaspatial.Domain          Entities and business rules (no infrastructure dependencies)
  Metaspatial.Contracts       Public API request/response shapes
  Metaspatial.Application     Use cases, queries, validation, tenant context
  Metaspatial.Infrastructure  EF Core/PostgreSQL, Identity, audit log, seeding
  Metaspatial.Api             HTTP endpoints, auth, RBAC filter, middleware
tests/Metaspatial.Tests       Unit + integration tests
web/                          React + TypeScript + Three.js client
docs/                         Architecture and deployment
```

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for design and decisions.
