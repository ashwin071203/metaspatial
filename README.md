# METASPATIAL

**A supply-chain operations platform with a 3D digital twin.** See your whole distribution network (warehouses, stores, trucks and stock) in 3D. Plan in plain language, forecast demand with backtested models, optimise plans with a solver, test "what if?" before it happens, ask questions of your own documents, and approve every decision before anything changes.

> **Try it without signing up.** When showcase mode is on, the sign-in page has a **Try the demo company** section labelled *Fictional data*. Click a role, for example *Operations Director* (marked "Start here"), and you are inside a fully populated, simulated company. The demo's people, roles and master data are read-only so every visitor gets the same demo. Real organizations on the same server are separate and unaffected.

---

## Contents

1. [What is this about?](#what-is-this-about)
2. [Feature tour](#feature-tour)
3. [Roles and what each one can do](#roles-and-what-each-one-can-do)
4. [Live workspaces vs. the demo company](#live-workspaces-vs-the-demo-company)
5. [Technology](#technology)
6. [Architecture](#architecture)
7. [Project structure](#project-structure)
8. [Getting started](#getting-started)
9. [How to use it](#how-to-use-it)
10. [Using Claude (optional)](#using-claude-optional)
11. [Security](#security)
12. [Configuration](#configuration)
13. [Tests](#tests)
14. [Further documentation](#further-documentation)

---

## What is this about?

A distributor runs warehouses (distribution centres) and stores, moves stock between them by truck and buys from suppliers. The day-to-day questions are always the same:

- *Where are we about to run out, and what will it cost us?*
- *Should we move stock from another site, or buy more, and from whom?*
- *What happens if a highway closes, a supplier strikes or demand doubles for a festival?*
- *Who is allowed to spend how much, and who approved what?*

Most teams answer these with spreadsheets, phone calls and gut feel. METASPATIAL puts them in one place:

| Need | What METASPATIAL gives you |
|---|---|
| **See** | A live 3D twin of the network: sites, lanes, moving trucks, stock levels and risk, plus a walk-through view of each warehouse. |
| **Decide** | Write a goal in plain language (*"Prevent TV stock-outs in Coimbatore over the next 7 days within ₹5 lakh"*). A pipeline of six planning agents scopes, forecasts, plans transfers, sources purchases and costs the options, showing every step. |
| **Predict** | Demand forecasts for 7 to 90 days, backtested on days the model never saw, with prediction intervals and SHAP explanations of what drove each forecast. |
| **Optimise** | Solver-built plans (Google OR-Tools) for stock transfers, purchasing and truck allocation. "Proven optimal" appears only when the solver proves it. A Monte Carlo risk simulation compares stock-out risk with and without a plan. |
| **Ask** | A **Knowledge Copilot** over your contracts, SOPs and supplier terms. It answers only from documents you are allowed to read, and every statement cites a passage you can check. |
| **Control** | Nothing happens without approval. Proposals go to the people whose **approval limit** covers the spend, nobody can approve their own proposal, and every action is in the **audit trail**. Each decision shows its **lineage**, from forecast to execution. |
| **Test** | **Scenario Studio** simulates the network twice, as it is and with your disruptions, and compares lost sales, fill rate, margin and deliveries side by side in 3D. |
| **Record** | Real stock movements, purchase orders and shipments, each attributed to a person and timestamped. CSV import is available for everything. |

The sample data and currency are Indian (₹, lakh/crore, South Indian cities), but the model is generic: your own categories, sites, lanes, products and suppliers.

---

## Feature tour

The sidebar groups the modules the way an operations team works. Each person only sees the modules their role allows.

### Operate

| Module | What it does |
|---|---|
| **Operations Twin** | 3D map of the network: sites coloured by stock risk, lanes, trucks moving in real time, and a live event ticker. Click a site for its stock, cover and inbound shipments. **Walk inside** opens a 3D warehouse with racks filled to actual stock levels. Layers show pending proposals as "ghosts" and draw recommended plans as routes. A 2D map is available on machines without WebGL. |
| **Executive Overview** | KPIs (inventory value, stock-out risk, warehouse utilization, network days of cover, on-time shipments, fleet utilization), each with an explanation of how it is calculated. |
| **Command** | Write *directives* in plain language. Chips show how the text was understood before you send it. Six deterministic agents (scope → forecast → projection → transfer plan → sourcing → costing) produce ranked options with their reasoning, timings and output. With the ML service running, an extra **optimise** step adds an OR-Tools plan as one more option. |
| **Approvals** | Proposals (from directives or the Optimization Center) routed by approval limit, each with a **decision lineage**: forecast → solver → simulation → approval → execution. Approve or reject with a note. Approval executes the plan: trucks are scheduled and purchase orders placed. If stock or trucks are no longer available, the approval is recorded but marked not executed, with the reason. |
| **Scenario Studio** | What-if analysis with presets (*Festival rush*, *Highway washout*, *Supplier strike*) or your own lane closures, supplier delays and demand spikes. It shows control and scenario worlds side by side in 3D with a day scrubber, a lost-sales chart, CSV export and a print view. Checkpoints let you save and rewind the live simulation. |
| **Demand Intelligence** | Backtested forecasts for 7, 14, 30 or 90 days from recorded sales: five models (seasonal naive, moving average, weekday profile, gradient boosting, XGBoost) compared by rolling-origin MAE / RMSE / WAPE / MASE, best chosen per position, intervals from backtest errors, SHAP for XGBoost, stock-out day and recommended order. Needs the ML service. |
| **Optimization Center** | OR-Tools CP-SAT plans for transfers, procurement (MOQ, capacity, budget) and truck allocation. "Proven optimal" only when the solver proves it; infeasible problems say why. Transfer and procurement plans go to Approvals like any other. |
| **Risk Simulation** | Seeded Monte Carlo of stock-outs over the coming days, as is and with a proposal or optimisation plan on the same draws. Results show on the twin (3D and 2D). |
| **Knowledge Copilot** | Ask questions of uploaded PDF, DOCX, TXT, Markdown and CSV documents. Hybrid keyword + vector search with reranking, role-restricted documents, and answers cited to passages. Without an API key it quotes the passages; with one, Claude writes an answer whose citations are checked. |

### Records

| Module | What it does |
|---|---|
| **Inventory** | Stock per site and product, days of cover, reorder point and safety stock. *Record movement* covers receipts, sales, adjustments (with a reason) and stock counts. The *Ledger* lists every movement and who recorded it. CSV import handles opening stock and sales history. |
| **Procurement** | Suppliers with on-time scorecards and purchase orders (placed → received into stock, or cancelled). In the demo you can also issue an **RFQ**: every supplier quotes, and the recommended quote is the cheapest once lateness is priced in. |
| **Logistics** | Fleet, lanes and shipments. Dispatch a truck with its products: *planned → departed* (stock leaves) *→ delivered* (stock arrives). The form shows what is free to ship and how full the truck is. |
| **Finance** | Purchases, freight, trucking, margin lost to stock-outs and cost of holding stock, with how each figure is calculated. |

### Setup and Govern

| Module | What it does |
|---|---|
| **Master data** | Categories, sites (location, capacity, zones), lanes, vehicles, products, suppliers and stock policies, entered with forms or CSV. **Check file** lists every row error before saving, and imports are all-or-nothing. |
| **Members & Roles** | Invite people with a one-time link (no email server needed), change roles, issue password-reset links, remove members. A permissions matrix edits what each role can do and its approval limit. |
| **Audit Trail** | Every security and business event: sign-ins, invitations, role changes, directives, approvals, stock movements, imports. |

### Throughout the app

- **Real-time updates** over SignalR: the twin, the activity feed, the approval count and the simulation clock update without refreshing.
- **Simulation clock** (demo only): run, pause, choose the speed (1 min/s to 4 h/s), step by an hour or a day, or reset to the baseline.
- **AI that never acts on its own.** Forecasts, solver plans, simulations and copilot answers are advice. Anything that would change stock, orders or shipments becomes a proposal and goes through **Approvals**. Every model run is recorded in a model registry and the audit trail.
- **No API key needed.** Forecasting, optimisation, simulation and document search run locally. Claude is an optional extra for reading directives and writing copilot answers.
- **Global search** for SKUs and products (`/` key).
- **Accessible, consistent UI**: dark theme, keyboard support, and empty states that say what to do next. There is no fake data: anything simulated is labelled.

---

## Roles and what each one can do

Each organization gets seven system roles. An administrator can change their permissions and approval limits, or create custom roles.

| Role | Main job | Can do | Approval limit |
|---|---|---|---|
| **Operations Director** | Sets goals and approves big decisions | Submit directives, approve, run simulations, record stock, manage master data, see finance and members | ₹2.5 Cr |
| **Supply Chain Planner** | Plans stock | Propose plans, run simulations and scenarios, record stock, manage master data | none (proposes, cannot approve) |
| **Procurement Manager** | Buys | Purchase orders, RFQs and awards, receive goods, approve | ₹15 L |
| **Logistics Manager** | Moves stock | Dispatch trucks, confirm departures and deliveries, run simulations, approve | ₹5 L |
| **Finance Manager** | Watches cost | Finance views, approve | ₹50 L |
| **Viewer** | Observes | Read-only access to dashboards, twin, records | none |
| **Workspace Administrator** | Manages access | Members, roles, permissions, master data, audit trail | none (manages access, holds no spending authority) |

**AI modules.** Every role except the Workspace Administrator can view forecasts, optimisation and simulation results, and ask the Knowledge Copilot. The Planner, Procurement Manager, Logistics Manager and Operations Director can also run forecasts, optimisations and Monte Carlo simulations. The Planner, Procurement Manager and Operations Director can upload, restrict and delete copilot documents. A document can be restricted to specific roles.

**Who adds stock?** Opening stock comes in through *Inventory → Import CSV* or *Master data*. After that, stock changes only through recorded events: receipts and sales (*Inventory → Record movement*, for Planner, Director, Procurement and Logistics), receiving a purchase order (Procurement), and delivering a shipment (Logistics).

**Try the approval flow in the demo:** sign in as *Supply Chain Planner*, run a directive in **Command**, choose **Propose** on an option, then sign in as *Logistics Manager* or *Operations Director* and approve it in **Approvals**.

---

## Live workspaces vs. the demo company

| | **Live workspace** (your data) | **Demo company** (fictional) |
|---|---|---|
| Created by | First-run setup on an empty install | Only when `Seed__Demo=true` |
| Data | Starts empty, you add it | *Southern Electronics Distribution*, an electronics distributor across South India |
| Time | Real time | Simulation clock you control |
| Stock changes | Only when someone records a movement | The simulation sells, ships and receives |
| Plans and scenarios | Forecasts from recorded history (28-day trailing demand) | Run on the simulation |
| Approved plan | Creates real open POs and planned shipments that people confirm | Executed by the simulation |

A second fictional organization (*Northwind*) is seeded to prove that organizations cannot see each other's data.

---

## Technology

### Backend (`src/`)

| Area | Technology |
|---|---|
| Runtime | **.NET 10**, ASP.NET Core **minimal APIs** |
| Data | **PostgreSQL 17** with **pgvector** (document embeddings; without the extension, an exact in-app scan is used), **Entity Framework Core 10** (Npgsql, snake_case naming, migrations) |
| Identity | ASP.NET Core **Identity** with cookie authentication; permission-based authorization (RBAC) enforced on every endpoint |
| Validation | **FluentValidation** |
| Real-time | **SignalR** (simulation clock, events, approvals) |
| Simulation | Discrete-event simulation engine (sales, shipments, deliveries, supplier lead times) as a hosted background service, plus a seeded **Monte Carlo** stock-out risk simulation |
| Document search | Hybrid retrieval: PostgreSQL full-text search plus vector similarity, merged by reciprocal rank fusion, then reranked |
| AI (optional) | **Anthropic C# SDK**: Claude reads free-form directives into structured requirements and writes cited copilot answers |
| Logging | **Serilog** (structured logs) |
| API docs | **OpenAPI** with **Scalar** UI at `/api/docs` (Development) |

### Frontend (`web/`)

| Area | Technology |
|---|---|
| Framework | **React 19** + **TypeScript**, built with **Vite** |
| 3D | **Three.js** via **React Three Fiber**, **drei** and **postprocessing** |
| Data fetching | **TanStack Query** |
| State | **Zustand** |
| Routing | **React Router** |
| UI primitives | **Radix UI** (dialogs, menus, popovers, tooltips), **lucide** icons, **Motion** animations |
| Styling | Hand-written **CSS Modules** and design tokens (no CSS framework) |
| Real-time | **@microsoft/signalr** |

### ML service (`ml/`)

An internal Python service. Only the API can call it, and it stores no data.

| Area | Technology |
|---|---|
| Runtime | **Python**, **FastAPI** on Uvicorn, **Pydantic** |
| Forecasting | **NumPy**, **scikit-learn** (gradient boosting) and **XGBoost**; rolling-origin backtests; exact TreeSHAP explanations (XGBoost `pred_contribs`) |
| Optimisation | **Google OR-Tools** CP-SAT solver |
| Documents | **pypdf** and **python-docx** for text extraction; **fastembed** (ONNX, CPU) with `BAAI/bge-small-en-v1.5` embeddings (384 dimensions) and the `ms-marco-MiniLM-L-6-v2` cross-encoder reranker. Models run locally, with no external API |
| Container | Read-only root filesystem, non-root user, models baked into the image, shared-token authentication |

### Quality and operations

| Area | Technology |
|---|---|
| Backend tests | **xUnit** + **Testcontainers** (real PostgreSQL with pgvector in Docker), 170 tests. The AI tests use a scripted ML double by default and can run against the real ML service |
| ML tests | **pytest**, 52 tests, run inside Docker |
| Frontend tests | **Vitest** + Testing Library, plus **Playwright** end-to-end suites (demo and fresh-install journeys) |
| Linting | **oxlint**, TypeScript strict mode |
| Deployment | **Docker Compose**: PostgreSQL with pgvector (`db/Dockerfile`) + API + ML service + **nginx** (serves the SPA, proxies `/api`, sets security headers) |
| Backups | `scripts/backup` and `scripts/restore` (bash and PowerShell) |

---

## Architecture

```
   Browser (React + Three.js)
        │  HTTPS, same-origin cookies, SignalR websocket
        ▼
   nginx ── serves the built SPA, proxies /api (including the SignalR hub), security headers
        │
        ▼
   Metaspatial.Api            HTTP endpoints, auth, permission checks, rate limiting, SignalR hubs
        │
        ▼
   Metaspatial.Application    Use cases: directives & agents, proposals, scenarios, simulation,
        │                     inventory, operations, master data, access control (tenant context),
        │                     intelligence (forecasts, optimisation, Monte Carlo), knowledge, governance
        ▼
   Metaspatial.Domain         Entities and business rules (no framework dependencies)
        ▲
   Metaspatial.Infrastructure EF Core + PostgreSQL/pgvector, Identity, audit log, demo seed,
        │                     Claude reader and copilot writer, ML client
        ▼  internal HTTP + shared token (never exposed publicly)
   ML service (ml/)           FastAPI: forecasts and backtests, OR-Tools solver,
                              document extraction, embeddings, reranking
```

Main ideas:

- **Clean architecture.** The domain knows nothing about the database or HTTP. Infrastructure implements the interfaces the application layer defines.
- **Multi-tenant.** Organization → workspaces → members with a role. Every query is scoped to the current workspace, and one service (`AccessService`) decides permissions and approval limits.
- **Deterministic agents.** Plans are explainable and reproducible from stored requirements. The optional language model only *reads* text and never acts.
- **Human-in-the-loop.** Plans are recommendations until someone with enough authority approves them.
- **Predict → Optimize → Simulate → Explain → Validate → Approve → Execute.** The AI features follow this chain. The ML service computes; the API checks permissions, validates results and records them; only an approval changes anything. The ML service has no database access and only sees what the API sends it. See [docs/AI_ARCHITECTURE.md](docs/AI_ARCHITECTURE.md).

Design decisions (44 ADRs) are recorded in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

---

## Project structure

```
Metaspatial/
├── src/
│   ├── Metaspatial.Domain/          Entities and rules: Access (roles, permissions), Network, Inventory,
│   │                                Operations, Proposals, Scenarios, Simulation, Intelligence,
│   │                                Knowledge, Governance
│   ├── Metaspatial.Contracts/       Request/response DTOs shared by the API
│   ├── Metaspatial.Application/     Use cases, one folder per module:
│   │                                Access, Admin, Directives, Inventory, MasterData, Network,
│   │                                Operations, Overview, Proposals, Scenarios, Simulation,
│   │                                Intelligence, Knowledge, Governance
│   ├── Metaspatial.Infrastructure/  EF Core DbContext + migrations, Identity, audit, seeding, Claude reader
│   │                                and copilot writer, knowledge index (pgvector), ML client
│   └── Metaspatial.Api/             Program.cs, Endpoints/, Security/ (start-up checks, CSRF, local-request rules)
├── tests/Metaspatial.Tests/         Domain unit tests + API integration tests against real PostgreSQL
├── web/                             React client, see web/README.md for the module map
│   ├── src/app/                     App shell, routes, workspace context
│   ├── src/components/              Shared UI (buttons, dialogs, toasts, tables) and the app shell
│   ├── src/features/<module>/       One folder per screen: page, its API calls, its styles
│   ├── src/lib/                     API client, types, permissions, formatting
│   ├── src/styles/                  Design tokens and global CSS
│   ├── e2e/  e2e-fresh/             Playwright suites (demo stack / empty install)
│   └── nginx.conf, Dockerfile       Production web container
├── ml/                              Python ML service: app/forecasting, app/optimization, app/documents, tests/
├── db/                              PostgreSQL 17 + pgvector image (Dockerfile)
├── docs/                            ARCHITECTURE.md (design + ADRs), DEPLOYMENT.md (operations), AI_*.md and
│                                    the per-feature AI documents
├── scripts/                         Database backup and restore (sh + ps1)
├── docker-compose.yml               PostgreSQL; --profile ml: ML service; --profile app: API + ML + web
├── .env.example                     Configuration template (copy to .env, never commit .env)
└── DEVELOPMENT_STATUS.md            What is built, test results, known issues
```

---

## Getting started

### Prerequisites

- .NET SDK 10+ (pinned in `global.json`)
- Node.js 22+ and npm
- Docker Desktop

### Option A: everything in containers

```bash
cp .env.example .env              # set POSTGRES_PASSWORD (12+ characters) and ML_INTERNAL_TOKEN (24+ random characters)
docker compose --profile app up -d --build
# open http://localhost:8088
```

The first build takes a while: the ML image (about 1.7 GB) includes its models, and PostgreSQL is built with pgvector from `db/Dockerfile`. An existing data volume keeps working with the new database image.

The database starts empty and the browser opens **Set up your organization**. The one-time setup code is printed in `docker compose logs api` (or set your own `SETUP_CODE` in `.env`).

To add the fictional demo company with one-click sign-in, set `DEMO_SEED=true`, `DEMO_ONE_CLICK=true` and `DEMO_PASSWORD` in `.env`.

### Option B: local development

```bash
# 1. Configuration
cp .env.example .env              # edit POSTGRES_PASSWORD

# 2. Database
docker compose up -d              # PostgreSQL on 127.0.0.1:5442

# 3. API secrets (stored outside the repo)
cd src/Metaspatial.Api
dotnet user-secrets set "ConnectionStrings:Metaspatial" "Host=localhost;Port=5442;Database=metaspatial_live;Username=metaspatial;Password=<POSTGRES_PASSWORD>"
# optional: the demo company with one-click sign-in
dotnet user-secrets set "Seed:Demo" "true"
dotnet user-secrets set "Demo:OneClick" "true"
dotnet user-secrets set "Seed:DemoPassword" "<a strong password>"
# optional: the ML service (needed by Demand Intelligence, the Optimization Center,
# the Knowledge Copilot and the Command optimise step). Set ML_INTERNAL_TOKEN in .env first.
docker compose --profile ml up -d --build          # 127.0.0.1:8090, loopback only
dotnet user-secrets set "Ml:BaseUrl" "http://127.0.0.1:8090"
dotnet user-secrets set "Ml:InternalToken" "<the same value as ML_INTERNAL_TOKEN>"

# 4. API (migrates the database on first start)
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls http://localhost:5080

# 5. Web app (new terminal)
cd web && npm install && npm run dev      # http://localhost:5173
```

In local development the setup page does not ask for a setup code, but only for requests from the same machine.

Without the ML service, everything else works, and the AI modules say the service is unavailable.

### Sharing the demo publicly (optional)

To show the demo from your own machine, run Option A with `DEMO_SEED=true` and `DEMO_ONE_CLICK=true`, on a database that holds no real data. Then start a tunnel to the web container:

```bash
docker run -d --name metaspatial-tunnel --network metaspatial_default \
  cloudflare/cloudflared:latest tunnel --no-autoupdate --url http://web:8080
docker logs metaspatial-tunnel    # shows the https://….trycloudflare.com link
```

The link is random, changes when the tunnel restarts, and works only while the machine is on. For a fixed address, use a named Cloudflare tunnel on your own domain or a cloud host (see [docs/DEPLOYMENT_GUIDE.md](docs/DEPLOYMENT_GUIDE.md)). `docker stop metaspatial-tunnel` takes it offline.

### Free hosting for the demo (Render + Neon)

A permanent public demo at no cost, split across free plans:

| Part | Host | Files |
|---|---|---|
| Web app + API, one container (the API serves the built web app with the same security headers as nginx) | Render free web service | [render.yaml](render.yaml), [Dockerfile](Dockerfile) |
| Database: the fictional demo companies only | Neon free PostgreSQL (includes pgvector) | none; the API migrates and seeds it |
| ML service | A second Render free web service, root directory `ml/` | [ml/Dockerfile](ml/Dockerfile) |

In Render, choose **New → Blueprint** and pick this repository, then enter the secrets it asks for:
- `ConnectionStrings__Metaspatial`: Neon's direct (not pooled) host, as `Host=…;Database=…;Username=…;Password=…;SSL Mode=Require`.
- `Seed__DemoPassword`.
- For the ML service: create a second free web service from this repository with root directory `ml`, health check `/health`, and the environment `ML_INTERNAL_TOKEN` (48 random characters), `ML_EMBED_BATCH=4`, `ML_RERANK_BATCH=4`, `ML_MAX_CONCURRENT=1`, `OMP_NUM_THREADS=1` and `MALLOC_ARENA_MAX=2`. With these settings it stays within the 512 MB limit (peak 482 MB with the AI tests running against it). Then give the main service `Ml__BaseUrl` (the ML service's address), `Ml__InternalToken` (the same token) and `Ml__TimeoutSeconds=300`, so a request can wait while the ML service wakes up.
- On a free plan the ML service has a public address. Every route except `/health` refuses requests without the token. Without the ML service, forecasts, the optimiser and the Knowledge Copilot say "unavailable", and everything else works.
- A private Hugging Face Docker Space ([deploy/huggingface/](deploy/huggingface/)) is an alternative, but Docker Spaces on free CPU now need a paid PRO plan.

Free plans sleep when idle: the first visit after about 15 minutes takes about a minute to wake the app. Sessions end when the app restarts. Never point this deployment at a database with real data.

---

## How to use it

### 1. First run: create your organization

On an empty database, the sign-in page sends you to **Set up your organization**. Enter the organization name and your name, email and password. On a server you also enter the setup code from the API log, so whoever reaches a fresh server first cannot claim it. Setup creates the organization, a workspace called *Main network*, the seven roles and your administrator account. It works once only.

### 2. Add your network

In **Master data**, add categories, sites, lanes, vehicles, products, suppliers and stock policies, with forms or CSV. Each tab offers a template file. Then use **Inventory → Import CSV** to load *opening stock* and, if you have it, *sales history*, which feeds demand rates without changing stock. Sales history is also what Demand Intelligence forecasts from.

### 3. Invite your team

In **Members & Roles → Invite someone**, enter an email, name and role. You get a one-time link to send privately. It expires after 7 days and is stored only as a hash. The person opens it, chooses a password and joins. Someone who already has an account confirms with their existing password. People can also start from **Register** on the sign-in page by pasting their invitation link. There is no open sign-up.

### 4. Run day to day

- **Inventory → Record movement**: receipts, sales, adjustments and counts.
- **Procurement → New purchase order** within your approval limit, then **Receive into stock** when goods arrive.
- **Logistics → Dispatch** a truck, then mark it **Departed** and **Delivered**.
- **Command**: describe a goal, review the agents' options, **Propose** one.
- **Approvals**: approvers with enough authority approve; the plan becomes real POs and shipments. Open **Decision lineage** to see how the plan was produced.
- **Demand Intelligence**: choose a horizon and run a forecast. Open a position to see the backtest errors, the interval and what drove the forecast.
- **Optimization Center**: solve transfers, procurement or truck allocation, then send a transfer or procurement plan to Approvals.
- **Risk Simulation**: compare stock-out risk with and without a proposal, and turn on the *Risk* layer on the twin.
- **Knowledge Copilot**: upload contracts or SOPs, restrict them to roles if needed, ask questions and check each citation.
- **Scenario Studio**: test disruptions before they happen.
- **Audit Trail**: see who did what.

### Example directives

- *Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh*
- *Prepare for a 40% demand surge on laptops across the network for the next 2 weeks*
- *Rebalance smartphone stock between the DCs for 10 days*
- *Assess stock-out risk at every site for the next 5 days*

### Demo accounts

With the demo seeded, these accounts exist. With showcase mode on, you sign in with one click and need no password.

| Account | Role |
|---|---|
| director@southern.example | Operations Director |
| planner@southern.example | Supply Chain Planner |
| procurement@southern.example | Procurement Manager |
| logistics@southern.example | Logistics Manager |
| finance@southern.example | Finance Manager |
| viewer@southern.example | Viewer |
| admin@southern.example | Workspace Administrator |
| admin@northwind.example | Admin of a **different** organization (isolation testing; not offered for one-click) |

---

## Using Claude (optional)

Claude is used in two places. Neither is required.

### Reading directives

By default a built-in rule-based parser reads directives. With Anthropic credentials, a **Read with AI** button appears, and Claude (`claude-opus-5-5`) turns free wording such as *"Kovai can't run dry on phones before Pongal, keep it under 2 lakh"* into the same structured requirements. The server then checks the result before it is shown:

- unknown sites, SKUs and categories are dropped;
- the horizon, budget and surge are clamped to the parser's limits;
- highlighted phrases must appear in the original text.

The reading is labelled **AI reading** with the model name, and the audit log records which reader was used. The model never acts; the agents and approvals stay the same. If the model is unavailable, the built-in reading is used and the reason is shown.

### Writing copilot answers

Without a model, the Knowledge Copilot shows the most relevant passages with their sources. With Anthropic credentials, it sends the top passages to Claude, which writes an answer citing them. Passages flagged as possible prompt injection are never sent. Every citation must point to a passage the model was given; otherwise the answer is discarded and the passages are shown instead. If the documents do not answer the question, the copilot says so rather than guessing.

### Enabling Claude

The same credentials enable both:

```bash
ant auth login                    # or set ANTHROPIC_API_KEY
# With `ant auth login`, also set Ai__Enabled=true.
cd src/Metaspatial.Api && dotnet user-secrets set "ANTHROPIC_API_KEY" "<your key>"
```

For containers, put `ANTHROPIC_API_KEY` in `.env`. Settings (section `Ai`): `Model` (`claude-opus-5-5`), `Effort` (`low`), `TimeoutSeconds` (`45`), and `RateLimiting:AiPerMinute` (`10` per user). Readings are cached for 15 minutes per user and text.

If you also use Claude Code and it warns that its own `/login` is expiring or has ended, run `/login` there first. Otherwise Claude Code can switch to the `ant auth login` sign-in without asking, which sends the conversation to that Console organization and bills it there.

---

## Security

- **Server-side authorization.** Every endpoint requires a named permission. Hiding a button in the UI is never the protection.
- **Sessions.** HttpOnly, `SameSite=Strict` cookies. A CSRF header is required on state-changing calls. Sessions are re-validated every minute, so a removed member or changed password takes effect quickly.
- **Sign-in protection.** Rate limiting per IP, lockout after 5 failed attempts (10 minutes), and the same work done for unknown emails so response times do not reveal which accounts exist.
- **Invitations and reset links.** Single-use, expiring, stored only as SHA-256 hashes. After an administrator issues a reset link, that member's approval authority pauses for 24 hours.
- **Separation of duties.** Nobody approves their own proposal. Administrators manage access but hold no spending authority.
- **Tenant isolation.** Every query is scoped to the workspace and organization, and tests verify this.
- **Safe production start-up.** Production refuses to start with demo data outside showcase mode, a placeholder or short database password, a missing key store, a disabled or short setup code, or a malformed AI key.
- **Headers.** CSP, HSTS, COOP/CORP, Permissions-Policy, `X-Content-Type-Options`, frame denial (API and nginx).
- **Internal ML service.** Reachable only from the API (on the compose network, or 127.0.0.1 for local development). It requires a shared token of 24+ characters, runs read-only as a non-root user and stores no data.
- **AI cannot act.** AI features run with the requesting user's permissions in their own workspace, and they only propose. Changes go through approvals and are re-checked when executed.
- **Copilot safeguards.** Retrieval only returns documents the user's role may read. Uploaded text is screened for prompt injection, and citations are verified before an answer is shown.
- **Audit trail** of every security and business event.

---

## Configuration

| Setting | Default | Purpose |
|---|---|---|
| `ConnectionStrings__Metaspatial` | none | PostgreSQL connection |
| `Seed__Demo` / `Seed__DemoPassword` | `false` | Fictional demo companies |
| `Demo__OneClick` | `false` | Showcase mode: one-click demo sign-in on the sign-in page |
| `Setup__Code` / `Setup__RequireCode` | generated / `true` | First-run setup code |
| `Simulation__HostEnabled` | `true` | Background simulation clock |
| `Simulation__AutoPauseMinutes` | `10` | Pause the demo clock when nobody is watching |
| `ANTHROPIC_API_KEY` | none | Optional Claude directive reader and copilot writer |
| `Ml__BaseUrl` / `Ml__InternalToken` | none | ML service address and shared token (24+ characters) |
| `Ml__TimeoutSeconds` | `120` | Timeout for ML service requests |
| `ML_INTERNAL_TOKEN` / `ML_PORT` (`.env`) | none / `8090` | Token and loopback port for the ML container |

The full list, the production rules and backup/restore are in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). Secrets come from the environment, user-secrets or `.env`, never from source.

---

## Tests

```bash
dotnet test                 # backend tests (incl. AI features); Testcontainers starts PostgreSQL + pgvector in Docker
docker build --target test ml   # ML service tests (pytest) inside Docker
ML_TEST_URL=http://127.0.0.1:8090 ML_TEST_TOKEN=<token> \
  dotnet test --filter "DemandIntelligence|Optimization|ControlTower|Knowledge|RiskSimulation"
                            # AI tests against the real ML service instead of the scripted double
cd web && npm test          # Vitest unit tests
cd web && npx tsc -b        # type check
cd web && npm run lint      # oxlint
cd web && npm run e2e       # Playwright against the demo stack (API :5081 with Seed__Demo=true,
                            #   Demo__OneClick=false, and npm run dev:demo)
cd web && npm run e2e:fresh # Playwright first-run journey against an empty throwaway install
                            #   (API :5082 with Seed__Demo=false, Setup__Code=<code>, Setup__RequireCode=true;
                            #   npm run dev:fresh; E2E_SETUP_CODE=<code>). Never point it at real data.
```

---

## Further documentation

| Document | Contents |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Design, module internals and architecture decision records |
| [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) | Production configuration, start-up checks, headers, backup and restore |
| [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md) | What is built, test results, known issues |
| [docs/AI_ARCHITECTURE.md](docs/AI_ARCHITECTURE.md) | AI features: Predict → Optimize → Simulate → Explain → Validate → Approve → Execute, with links to each feature’s document |
| [docs/TESTING_AND_VERIFICATION.md](docs/TESTING_AND_VERIFICATION.md) | What is tested, last results, and what is not yet verified |
| [docs/DEPLOYMENT_GUIDE.md](docs/DEPLOYMENT_GUIDE.md) | Running the ML service, pgvector and optional Claude |
| [docs/DEMAND_INTELLIGENCE.md](docs/DEMAND_INTELLIGENCE.md) | Forecast models, backtesting, metrics and explanations |
| [docs/OPTIMIZATION_ENGINE.md](docs/OPTIMIZATION_ENGINE.md) | Solver models, constraints and proof status |
| [docs/PREDICTIVE_DIGITAL_TWIN.md](docs/PREDICTIVE_DIGITAL_TWIN.md) | Monte Carlo risk simulation and twin overlays |
| [docs/AI_CONTROL_TOWER.md](docs/AI_CONTROL_TOWER.md) | The optimise step in directives |
| [docs/RAG_COPILOT.md](docs/RAG_COPILOT.md) | Knowledge Copilot: ingestion, retrieval, access control, injection defence, citations |
| [docs/AI_GOVERNANCE.md](docs/AI_GOVERNANCE.md) | Decision lineage and the model registry |
| [docs/API_REFERENCE.md](docs/API_REFERENCE.md) | Endpoints added by the AI features |
| [web/README.md](web/README.md) | Frontend module map and conventions |
| `http://localhost:5080/api/docs` | Interactive API reference (Development) |
