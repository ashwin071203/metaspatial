# METASPATIAL

**A supply-chain operations platform with a 3D digital twin and AI planning.** See your distribution network (warehouses, stores, trucks and stock) in 3D. Write goals in plain language, forecast demand with backtested models, build plans with a mathematical solver, test "what if?" with Monte Carlo and scenario simulation, ask questions of your own documents, and approve every decision before anything changes.

> **Live demo: [metaspatial.onrender.com](https://metaspatial.onrender.com)**
>
> On the sign-in page, open **Try the demo company** (*Fictional data*) and click a role. *Operations Director* is marked "Start here". You are inside a fully populated, simulated electronics distributor. No sign-up and no password are needed.
>
> The demo runs on free hosting. After about 15 minutes without visitors it sleeps, so the first page can take about a minute to load, and the first AI action can take another minute while the ML service wakes. The demo's people, roles and master data are read-only, so every visitor sees the same company.

---

## Contents

1. [What is this about?](#what-is-this-about)
2. [Feature tour](#feature-tour)
3. [How the AI works](#how-the-ai-works)
4. [Roles and what each one can do](#roles-and-what-each-one-can-do)
5. [Live workspaces vs. the demo company](#live-workspaces-vs-the-demo-company)
6. [Technology](#technology)
7. [Architecture](#architecture)
8. [Project structure](#project-structure)
9. [Getting started](#getting-started)
10. [Deployment](#deployment)
11. [How to use it](#how-to-use-it)
12. [Using Claude (optional)](#using-claude-optional)
13. [Security](#security)
14. [Configuration](#configuration)
15. [Tests](#tests)
16. [Further documentation](#further-documentation)

---

## What is this about?

A distributor runs warehouses (distribution centres) and stores, moves stock between them by truck and buys from suppliers. The questions are the same every day:

- *Where are we about to run out, and what will it cost us?*
- *Should we move stock from another site or buy more, and from whom?*
- *What happens if a highway closes, a supplier strikes or demand doubles for a festival?*
- *Who is allowed to spend how much, and who approved what?*

Most teams answer these with spreadsheets, phone calls and gut feel. METASPATIAL puts them in one place:

| Need | What METASPATIAL gives you |
|---|---|
| **See** | A live 3D twin of the network: sites, lanes, moving trucks, stock levels and risk, plus a walk-through view of each warehouse. A 2D map works on machines without WebGL. |
| **Decide** | Write a goal in plain language (*"Prevent TV stock-outs in Coimbatore over the next 7 days within ₹5 lakh"*). Six planning agents scope, forecast, plan transfers, source purchases and cost the options, showing every step. |
| **Predict** | Demand forecasts for 7 to 90 days, backtested on days the model never saw, with prediction intervals and SHAP explanations of what drove each forecast. |
| **Optimise** | Solver-built plans (Google OR-Tools) for stock transfers, purchasing and truck allocation. "Proven optimal" appears only when the solver proves it, and infeasible problems say why. |
| **Simulate** | A seeded Monte Carlo risk simulation compares stock-out risk with and without a plan. **Scenario Studio** replays the network with your disruptions. |
| **Ask** | A **Knowledge Copilot** over your contracts, SOPs and supplier terms. It answers only from documents you may read, and every statement cites a passage you can check. |
| **Control** | Nothing happens without approval. Proposals go to people whose **approval limit** covers the spend, nobody approves their own proposal, every decision shows its **lineage** from forecast to execution, and every action is in the **audit trail**. |
| **Record** | Real stock movements, purchase orders and shipments, each attributed to a person and timestamped, with CSV import for everything. |

The sample data and currency are Indian (₹, lakh/crore, South Indian cities). The model itself is generic: your own categories, sites, lanes, products and suppliers.

---

## Feature tour

The sidebar groups the modules the way an operations team works. Each person sees only the modules their role allows.

### Operate

| Module | What it does |
|---|---|
| **Operations Twin** | 3D map of the network: sites coloured by stock risk, lanes, trucks moving in real time, and a live event ticker. Click a site for its stock, cover and inbound shipments. **Walk inside** opens a 3D warehouse with racks filled to actual stock levels. Layers show labels, lanes, shipments, Monte Carlo **risk**, and pending **proposals** as translucent "ghosts". |
| **Executive Overview** | KPIs (inventory value, stock-out risk, warehouse utilization, network days of cover, on-time shipments, fleet utilization), each with an explanation of how it is calculated. |
| **Command** | Write *directives* in plain language. Chips show how the text was understood before you send it. Six deterministic agents (scope → forecast → projection → transfer plan → sourcing → costing) produce ranked options with their reasoning, timings and output. When the ML service is available, an extra **optimise** step adds an OR-Tools plan as one more option. If it is not, the directive still completes and says the optimiser was not used. |
| **Approvals** | Proposals from directives and the Optimization Center, routed by approval limit. Each shows its **decision lineage** (Predict → Optimize → Simulate → Explain → Validate → Approve → Execute) and **Preview on twin**. Approving executes the plan: trucks are scheduled and purchase orders placed. If stock or trucks are no longer available, the approval is recorded but marked not executed, with the reason. |
| **Scenario Studio** | What-if analysis with presets (*Festival rush*, *Highway washout*, *Supplier strike*) or your own lane closures, supplier delays and demand spikes. It shows control and scenario worlds side by side in 3D with a day scrubber, a lost-sales chart, CSV export and a print view. Checkpoints save and rewind the live simulation. |
| **Demand Intelligence** | Forecasts for 7, 14, 30 or 90 days from recorded sales. Five models (seasonal naive, moving average, weekday profile, gradient boosting, XGBoost) are compared by rolling-origin backtests on MAE, RMSE, WAPE and MASE, and the best model is chosen per product and site. Each forecast has an interval from backtest errors, TreeSHAP explanations for XGBoost, a stock-out day and a recommended order. MAPE is deliberately not used. |
| **Optimization Center** | OR-Tools CP-SAT plans for **transfers** (move surplus stock on free trucks), **procurement** (MOQ, capacity and budget) and **logistics** (assign trucks to deliveries by deadline). Each run reports its proof status, cost, baseline and expected saving. Transfer and procurement plans go to Approvals; logistics plans are advisory. |
| **Risk Simulation** | Seeded Monte Carlo of stock-outs over the coming days, with demand and supplier delays resampled. It evaluates the network as it is and with a proposal or optimisation plan *on the same random draws*, so the difference is the plan's effect. The same seed gives the same result. Results show on the twin in 3D and 2D. |
| **Knowledge Copilot** | Upload PDF, DOCX, TXT, Markdown or CSV documents (up to 10 MB), optionally restricted to roles. Questions use hybrid keyword and vector search, reranking and role-based access. Answers cite numbered passages. Without a language model it shows the passages themselves; with Claude it writes an answer whose citations are checked. |

### Records

| Module | What it does |
|---|---|
| **Inventory** | Stock per site and product, days of cover, reorder point and safety stock. *Record movement* covers receipts, sales, adjustments (with a reason) and stock counts. The *Ledger* lists every movement and who recorded it. CSV import handles opening stock and sales history. |
| **Procurement** | Suppliers with on-time scorecards and purchase orders (placed → received into stock, or cancelled). In the demo you can also issue an **RFQ**: every supplier quotes, and the recommended quote is the cheapest once lateness is priced in. |
| **Logistics** | Fleet, lanes and shipments. Dispatch a truck with its products: *planned → departed* (stock leaves) *→ delivered* (stock arrives). The form shows what is free to ship and how full the truck is. In live workspaces, **GPS link** lets the driver share the truck's real position from their phone. |
| **Finance** | Purchases, freight, trucking, margin lost to stock-outs and cost of holding stock, with how each figure is calculated. |

### Setup and Govern

| Module | What it does |
|---|---|
| **Master data** | Categories, sites (location, capacity, zones), lanes, vehicles, products, suppliers and stock policies, entered with forms or CSV. **Check file** lists every row error before saving, and imports are all-or-nothing. |
| **Members & Roles** | Invite people with a one-time link (no email server needed), change roles, issue password-reset links, remove members. A permissions matrix edits what each role can do and its approval limit. |
| **Audit Trail** | Every security and business event: sign-ins, invitations, role changes, directives, approvals, stock movements, imports, forecasts, optimisations, Monte Carlo runs, and copilot uploads, questions and access changes. |

### Throughout the app

- **Real-time updates** over SignalR: the twin, the activity feed, the approval count and the simulation clock update without refreshing.
- **Simulation clock** (demo only): run, pause, choose the speed (1 min/s to 4 h/s), step by an hour or a day, or reset to the baseline. It pauses itself when nobody is watching.
- **Global search** for SKUs and products (`/` key).
- **No fake data.** Anything simulated is labelled. Empty states say what to do next.
- **Accessible, consistent UI**: dark theme and keyboard support.

---

## How the AI works

Every AI feature follows one chain: **Predict → Optimize → Simulate → Explain → Validate → Approve → Execute**.

| Step | Where it happens |
|---|---|
| **Predict** | Demand Intelligence forecasts from recorded sales, backtested on held-out days. |
| **Optimize** | OR-Tools builds a plan from the forecast and the network's constraints. Constraints are never silently relaxed. |
| **Simulate** | Monte Carlo compares the plan against doing nothing on the same random draws. |
| **Explain** | SHAP drivers, backtest errors, solver proof status and the reasoning of each agent step. |
| **Validate** | The API checks every result against the workspace's own records and the user's permissions. |
| **Approve** | A person with enough authority, who is not the proposer, approves. |
| **Execute** | Only an approval creates purchase orders and shipments, and the plan is re-checked at that moment. |

Principles that hold throughout:

- **AI never acts on its own.** Forecasts, solver plans, simulations and copilot answers are advice. Anything that would change stock, orders or shipments becomes a proposal.
- **AI acts as you.** It runs with the requesting user's permissions in their own workspace.
- **Honest claims.** There is no "optimal" without a proof, no metric that was not computed, and no citation the model was not given.
- **Traceable.** Every model run is recorded in a model registry (`/intelligence/models`) and the audit trail, and every decision has a lineage.
- **No API key needed.** Forecasting, optimisation, simulation and document search run on local, free models. Claude is an optional extra for reading directives and writing copilot answers.

Details: [docs/AI_ARCHITECTURE.md](docs/AI_ARCHITECTURE.md).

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
| **Viewer** | Observes | Read-only access to dashboards, twin and records | none |
| **Workspace Administrator** | Manages access | Members, roles, permissions, master data, audit trail | none (manages access, holds no spending authority) |

**AI modules:**

| | View results and ask the copilot | Run forecasts, optimisations and Monte Carlo | Upload, restrict and delete copilot documents |
|---|---|---|---|
| Operations Director | ✓ | ✓ | ✓ |
| Supply Chain Planner | ✓ | ✓ | ✓ |
| Procurement Manager | ✓ | ✓ | ✓ |
| Logistics Manager | ✓ | ✓ | |
| Finance Manager, Viewer | ✓ | | |
| Workspace Administrator | | | |

**Who adds stock?** Opening stock comes in through *Inventory → Import CSV* or *Master data*. After that, stock changes only through recorded events: receipts and sales (*Inventory → Record movement*, for the Planner, Director, Procurement and Logistics), receiving a purchase order (Procurement), and delivering a shipment (Logistics).

**Try the approval flow in the demo:** sign in as *Supply Chain Planner*, run a directive in **Command** or a plan in the **Optimization Center**, choose **Propose**, then sign in as *Logistics Manager* or *Operations Director* and approve it in **Approvals**.

---

## Live workspaces vs. the demo company

| | **Live workspace** (your data) | **Demo company** (fictional) |
|---|---|---|
| Created by | First-run setup on an empty install | Only when `Seed__Demo=true` |
| Data | Starts empty; you add it | *Southern Electronics Distribution*, an electronics distributor across South India |
| Time | Real time | Simulation clock you control |
| Stock changes | Only when someone records a movement | The simulation sells, ships and receives |
| Forecasts and plans | From recorded sales history | From the simulation's history |
| Approved plan | Creates real open POs and planned shipments that people confirm | Executed by the simulation |

A second fictional organization (*Northwind*) is seeded to prove that organizations cannot see each other's data.

---

## Technology

### Backend (`src/`)

| Area | Technology |
|---|---|
| Runtime | **.NET 10**, ASP.NET Core **minimal APIs** |
| Data | **PostgreSQL 17** with **pgvector**, **Entity Framework Core 10** (Npgsql, snake_case naming, additive migrations). Without pgvector, an exact in-app vector scan is used |
| Identity | ASP.NET Core **Identity** with cookie authentication; permission-based authorization (RBAC) on every endpoint |
| Validation | **FluentValidation** |
| Real-time | **SignalR** (simulation clock, events, approvals, directive progress) |
| Simulation | Discrete-event simulation engine (sales, shipments, deliveries, supplier lead times) as a hosted background service, plus a seeded **Monte Carlo** risk simulation |
| Document search | PostgreSQL full-text search plus vector similarity, merged by reciprocal rank fusion, then reranked |
| ML client | Typed HTTP client with timeouts, retries and a circuit breaker |
| AI (optional) | **Anthropic C# SDK**: Claude reads free-form directives and writes cited copilot answers |
| Logging | **Serilog** (structured logs, correlation ids) |
| API docs | **OpenAPI** with a **Scalar** UI at `/api/docs` (Development) |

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

An internal Python service. Only the API calls it, it requires a shared token, and it stores no data.

| Area | Technology |
|---|---|
| Runtime | **Python 3.12**, **FastAPI** on Uvicorn, **Pydantic** |
| Forecasting | **NumPy**, **scikit-learn** (gradient boosting) and **XGBoost**; rolling-origin backtests; exact TreeSHAP explanations (XGBoost `pred_contribs`) |
| Optimisation | **Google OR-Tools** CP-SAT |
| Documents | **pypdf** and **python-docx** for extraction; **fastembed** (ONNX on CPU) with `BAAI/bge-small-en-v1.5` embeddings (384 dimensions) and the `ms-marco-MiniLM-L-6-v2` cross-encoder reranker. The models are baked into the image and run offline |
| Small hosts | Optional settings for batch size and request queueing keep it within 512 MB (see [Configuration](#configuration)) |

### Quality and operations

| Area | Technology |
|---|---|
| Backend tests | **xUnit** + **Testcontainers** (real PostgreSQL with pgvector in Docker), 172 tests. The AI tests use a scripted ML double by default and can run against the real ML service |
| ML tests | **pytest**, 52 tests, run in Docker |
| Frontend tests | **Vitest** + Testing Library (29 tests), plus **Playwright** end-to-end suites for the demo (22) and a fresh install (2) |
| Linting | **oxlint**, TypeScript strict mode |
| Containers | **Docker Compose**: PostgreSQL with pgvector, API, ML service and **nginx**. A root `Dockerfile` builds a single-container image (API serving the web app) for one-service hosts |
| Hosting | **Render** blueprint (`render.yaml`) with **Neon** PostgreSQL, all on free plans |
| Backups | `scripts/backup` and `scripts/restore` (bash and PowerShell) |

---

## Architecture

```
   Browser (React + Three.js)
        │  HTTPS, same-origin cookies, SignalR websocket
        ▼
   nginx (compose)  ── or ──  the API itself (single container)
        │   serves the built web app with strict security headers, proxies /api
        ▼
   Metaspatial.Api            HTTP endpoints, auth, permission checks, CSRF, rate limiting, SignalR hubs
        │
        ▼
   Metaspatial.Application    Use cases: directives and agents, proposals, scenarios, simulation,
        │                     inventory, operations, master data, access control, intelligence
        │                     (forecasts, optimisation, Monte Carlo), knowledge, governance
        ▼
   Metaspatial.Domain         Entities and business rules (no framework dependencies)
        ▲
   Metaspatial.Infrastructure EF Core + PostgreSQL/pgvector, Identity, audit log, demo seed,
        │                     Claude reader and copilot writer, knowledge index, ML client
        ▼  HTTP + shared token
   ML service (ml/)           FastAPI: forecasts and backtests, OR-Tools, document extraction,
                              embeddings, reranking. No database access.
```

Main ideas:

- **Clean architecture.** The domain knows nothing about the database or HTTP. Infrastructure implements the interfaces the application layer defines.
- **Multi-tenant.** Organization → workspaces → members with a role. A global query filter scopes every query to the current workspace, and one service (`AccessService`) decides permissions and approval limits.
- **Deterministic agents.** Plans are explainable and reproducible from stored requirements and seeds. A language model only *reads* text and never acts.
- **Human-in-the-loop.** Plans are recommendations until someone with enough authority approves them, and they are re-checked when executed.
- **Stateless ML.** The ML service computes on what the API sends it and returns results. The API validates and stores everything.

Design decisions (44 ADRs) are recorded in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

---

## Project structure

```
Metaspatial/
├── src/
│   ├── Metaspatial.Domain/          Entities and rules: Access, Audit, Directives, Governance, Intelligence,
│   │                                Inventory, Knowledge, Logistics, Network, Procurement, Proposals,
│   │                                Simulation, Tenancy
│   ├── Metaspatial.Contracts/       Request/response DTOs shared by the API
│   ├── Metaspatial.Application/     Use cases, one folder per module: Access, Admin, Directives, Governance,
│   │                                Intelligence, Inventory, Knowledge, MasterData, Network, Operations,
│   │                                Overview, Proposals, Scenarios, Simulation
│   ├── Metaspatial.Infrastructure/  EF Core DbContext + migrations, Identity, audit, seeding, ML client,
│   │                                knowledge index (pgvector), Claude reader and copilot writer
│   └── Metaspatial.Api/             Program.cs, Endpoints/, Security/ (start-up checks, CSRF, local-request rules)
├── tests/Metaspatial.Tests/         Domain unit tests + API integration tests against real PostgreSQL
├── web/                             React client (see web/README.md for the module map)
│   ├── src/app/                     App shell, routes, workspace context
│   ├── src/components/              Shared UI (buttons, dialogs, toasts, tables) and the app shell
│   ├── src/features/<module>/       One folder per screen: page, its API calls, its styles
│   ├── src/lib/                     API client, types, permissions, formatting
│   ├── src/styles/                  Design tokens and global CSS
│   ├── e2e/  e2e-fresh/             Playwright suites (demo stack / empty install)
│   └── nginx.conf, Dockerfile       Web container for compose
├── ml/                              Python ML service: app/forecasting, app/optimization, app/documents, tests/
├── db/                              PostgreSQL 17 + pgvector image
├── deploy/huggingface/              Alternative ML host (private Hugging Face Docker Space)
├── docs/                            Architecture, deployment, and one document per AI feature
├── scripts/                         Database backup and restore (sh + ps1)
├── Dockerfile                       Single-container image: API + built web app (used by Render)
├── render.yaml                      Render blueprint for the public demo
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

The first build takes a while. The ML image (about 1.7 GB) includes its models, and PostgreSQL is built with pgvector from `db/Dockerfile`. An existing data volume keeps working with the new database image.

The database starts empty and the browser opens **Set up your organization**. The one-time setup code is printed in `docker compose logs api` (or set your own `SETUP_CODE` in `.env`).

To add the fictional demo company with one-click sign-in, set `DEMO_SEED=true`, `DEMO_ONE_CLICK=true` and `DEMO_PASSWORD` in `.env`.

### Option B: local development

```bash
# 1. Configuration
cp .env.example .env              # edit POSTGRES_PASSWORD and ML_INTERNAL_TOKEN

# 2. Database and ML service
docker compose up -d                          # PostgreSQL (pgvector) on 127.0.0.1:5442
docker compose --profile ml up -d --build     # optional: ML service on 127.0.0.1:8090, loopback only

# 3. API secrets (stored outside the repo)
cd src/Metaspatial.Api
dotnet user-secrets set "ConnectionStrings:Metaspatial" "Host=localhost;Port=5442;Database=metaspatial_live;Username=metaspatial;Password=<POSTGRES_PASSWORD>"
dotnet user-secrets set "Ml:BaseUrl" "http://127.0.0.1:8090"                    # if the ML service runs
dotnet user-secrets set "Ml:InternalToken" "<the same value as ML_INTERNAL_TOKEN>"
# optional: the demo company with one-click sign-in
dotnet user-secrets set "Seed:Demo" "true"
dotnet user-secrets set "Demo:OneClick" "true"
dotnet user-secrets set "Seed:DemoPassword" "<a strong password>"

# 4. API (migrates the database on first start)
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls http://localhost:5080

# 5. Web app (new terminal)
cd web && npm install && npm run dev      # http://localhost:5173
```

In local development the setup page does not ask for a setup code, but only for requests from the same machine.

Without the ML service, everything else works. Demand Intelligence, the Optimization Center and the Knowledge Copilot say the service is unavailable, the Command optimise step is skipped, and Risk Simulation still runs because it is part of the API.

---

## Deployment

### Free public demo: Render + Neon

This is how [metaspatial.onrender.com](https://metaspatial.onrender.com) runs, at no cost:

| Part | Host | Source |
|---|---|---|
| Web app + API, one container. The API serves the built web app with the same security headers as nginx | Render free web service | [Dockerfile](Dockerfile), [render.yaml](render.yaml) |
| Database holding only the fictional demo companies | Neon free PostgreSQL (includes pgvector) | none; the API migrates and seeds it on start |
| ML service | A second Render free web service | [ml/Dockerfile](ml/Dockerfile) |

**1. Database.** Create a Neon project. In **Connect**, turn off connection pooling and note the direct host, database, user and password.

**2. Web app + API.** In Render choose **New → Blueprint**, pick this repository, and enter:
- `ConnectionStrings__Metaspatial`: `Host=<direct host>;Database=<db>;Username=<user>;Password=<password>;SSL Mode=Require`
- `Seed__DemoPassword`: a strong password (10+ characters with upper and lower case, a digit and a symbol)

The blueprint sets Production mode, the demo with one-click sign-in, and `/health` as the health check. The image migrates the database on start.

**3. ML service.** Create a second free web service from this repository with:
- root directory `ml`, Docker runtime, health check path `/health`;
- environment:
  - `ML_INTERNAL_TOKEN`: 48 random characters;
  - `ML_EMBED_BATCH=4`, `ML_RERANK_BATCH=4` and `ML_MAX_CONCURRENT=1`;
  - `OMP_NUM_THREADS=1` and `MALLOC_ARENA_MAX=2`.

With these settings it stays within the free plan's 512 MB. Its peak was 482 MB with the full AI test suite running against it.

Then give the main service:
- `Ml__BaseUrl`: the ML service's address;
- `Ml__InternalToken`: the same token;
- `Ml__TimeoutSeconds=300`, so a request can wait while the ML service wakes up.

Things to know about free plans:
- Both services sleep after about 15 minutes idle and wake on the next request.
- Sessions end when the app restarts. Free Render services have no persistent disk for the key store.
- On a free plan the ML service has a public address. Every route except `/health` refuses requests without the token.
- Never point this deployment at a database with real data.

A private Hugging Face Docker Space ([deploy/huggingface/](deploy/huggingface/)) can host the ML service instead, with `Ml__BearerToken` set to a Hugging Face read token. Docker Spaces on free CPU now need a paid PRO plan.

### Your own server

Use Option A on any machine with Docker, behind HTTPS. Production refuses unsafe settings at start-up (see [Security](#security)). Configuration, headers, backups and restore are covered in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) and [docs/DEPLOYMENT_GUIDE.md](docs/DEPLOYMENT_GUIDE.md).

### Sharing from your own machine

To show the demo temporarily, run Option A with `DEMO_SEED=true` and `DEMO_ONE_CLICK=true` on a database with no real data, and start a Cloudflare quick tunnel:

```bash
docker run -d --name metaspatial-tunnel --network metaspatial_default \
  cloudflare/cloudflared:latest tunnel --no-autoupdate --url http://web:8080
docker logs metaspatial-tunnel    # shows the https://….trycloudflare.com link
```

The link is random, can drop at any time, changes when the tunnel restarts, and works only while the machine is on. `docker rm -f metaspatial-tunnel` takes it offline.

---

## How to use it

### 1. First run: create your organization

On an empty database, the sign-in page sends you to **Set up your organization**. Enter the organization name and your name, email and password. On a server you also enter the setup code from the API log, so whoever reaches a fresh server first cannot claim it. Setup creates the organization, a workspace called *Main network*, the seven roles and your administrator account. It works once only.

### 2. Add your network

In **Master data**, add categories, sites, lanes, vehicles, products, suppliers and stock policies, with forms or CSV. Each tab offers a template file. Then use **Inventory → Import CSV** to load *opening stock* and, if you have it, *sales history*. Sales history feeds demand rates without changing stock, and it is what Demand Intelligence forecasts from.

### 3. Invite your team

In **Members & Roles → Invite someone**, enter an email, name and role. You get a one-time link to send privately. It expires after 7 days and is stored only as a hash. The person opens it, chooses a password and joins. Someone who already has an account confirms with their existing password. People can also start from **Register** on the sign-in page by pasting their invitation link. There is no open sign-up.

### 4. Run day to day

- **Inventory → Record movement**: receipts, sales, adjustments and counts.
- **Procurement → New purchase order** within your approval limit, then **Receive into stock** when goods arrive.
- **Logistics → Dispatch** a truck, then mark it **Departed** and **Delivered**.
- **Track it by GPS (optional):** once a shipment has departed, choose **GPS link** and send the link to the driver. They open it on their phone, with no account, and press **Start sharing my location**. The twin then shows the truck's real position (green ring), speed, last-seen time and the route driven.
  - The phone needs an `https://` address, and the page must stay open with the screen on. Readings taken without signal are sent when it returns.
  - Without GPS, the twin shows a position worked out from the departure time and ETA, and says it is **estimated**. The demo company's trucks are simulated and have no GPS.
  - A link reaches one trip only, is stored only as a hash, and stops working on delivery, when replaced, or after 7 days. The driver can stop at any time. Positions are deleted after 30 days (`Tracking__RetentionDays`, 1 to 365).
- **Demand Intelligence**: choose a horizon and **Run forecast**. Click a position for its forecast, backtest accuracy, interval and what drove it.
- **Optimization Center**: choose transfers, procurement or logistics and **Optimise**. Review the cost, baseline and proof status, then send a transfer or procurement plan to Approvals.
- **Risk Simulation**: compare stock-out risk with and without a proposal, and turn on the *Risk* layer on the twin.
- **Command**: describe a goal, review the agents' options, and **Propose** one.
- **Approvals**: approvers with enough authority approve, and the plan becomes real POs and shipments. Open **Decision lineage** to see how it was produced.
- **Knowledge Copilot**: upload contracts or SOPs, restrict them to roles if needed, ask questions, and check each citation.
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

By default a built-in rule-based parser reads directives. With Anthropic credentials, a **Read with AI** button appears, and Claude (`claude-opus-5-5`) turns free wording such as *"Kovai can't run dry on phones before Pongal, keep it under 2 lakh"* into the same structured requirements. The server checks the result before it is shown:

- unknown sites, SKUs and categories are dropped;
- the horizon, budget and surge are clamped to the parser's limits;
- highlighted phrases must appear in the original text.

The reading is labelled **AI reading** with the model name, and the audit log records which reader was used. If the model is unavailable, the built-in reading is used and the reason is shown.

### Writing copilot answers

Without a model, the Knowledge Copilot shows the most relevant passages with their sources. With Anthropic credentials, it sends the top passages to Claude, which writes an answer citing them.

- Passages flagged as possible prompt injection are never sent.
- Every citation must point to a passage the model was given; otherwise the answer is discarded and the passages are shown instead.
- If the documents do not answer the question, the copilot says so rather than guessing.

### Enabling Claude

The same credentials enable both:

```bash
ant auth login                    # or set ANTHROPIC_API_KEY
# With `ant auth login`, also set Ai__Enabled=true.
cd src/Metaspatial.Api && dotnet user-secrets set "ANTHROPIC_API_KEY" "<your key>"
```

For containers, put `ANTHROPIC_API_KEY` in `.env`. On Render, add it in the service's environment. Settings (section `Ai`): `Model` (`claude-opus-5-5`), `Effort` (`low`), `TimeoutSeconds` (`45`), and `RateLimiting:AiPerMinute` (`10` per user). Readings are cached for 15 minutes per user and text.

If you also use Claude Code and it warns that its own `/login` is expiring or has ended, run `/login` there first. Otherwise Claude Code can switch to the `ant auth login` sign-in without asking, which sends the conversation to that Console organization and bills it there.

---

## Security

- **Server-side authorization.** Every endpoint requires a named permission. Hiding a button in the UI is never the protection. Non-members get 404, members without the permission get 403.
- **Sessions.** HttpOnly, `SameSite=Strict` cookies. A CSRF header is required on state-changing calls. Sessions are re-validated every minute, so a removed member or changed password takes effect quickly.
- **Sign-in protection.** Rate limiting per IP, lockout after 5 failed attempts (10 minutes), and the same work done for unknown emails so response times do not reveal which accounts exist.
- **Invitations and reset links.** Single-use, expiring, stored only as SHA-256 hashes. After an administrator issues a reset link, that member's approval authority pauses for 24 hours.
- **Separation of duties.** Nobody approves their own proposal. Administrators manage access but hold no spending authority. Approvals use optimistic concurrency, so two approvers cannot both act on the same proposal.
- **Tenant isolation.** Every query is scoped to the workspace and organization, and tests verify this.
- **AI cannot act.** AI features run with the requesting user's permissions and only propose. Changes go through approvals and are re-checked when executed.
- **ML service.** It requires a shared token of 24+ characters, compared in constant time. It holds no database credentials and stores no data. In compose it is reachable only on the internal network or 127.0.0.1, runs read-only and as a non-root user. On free hosting its address is public, but every route except `/health` refuses requests without the token.
- **Copilot safeguards.** Retrieval returns only documents the user's role may read. Uploaded text is screened for prompt injection, and citations are verified before an answer is shown. Uploaded files are not kept; only their extracted text is.
- **Safe production start-up.** Production refuses to start with any of these:
  - demo data outside showcase mode;
  - a placeholder or short database password;
  - a missing key store;
  - a disabled or short setup code;
  - a malformed AI key.
- **Headers.** CSP, HSTS, COOP/CORP, Permissions-Policy, `X-Content-Type-Options` and frame denial, from nginx or from the API in single-container mode.
- **Audit trail** of every security and business event.

---

## Configuration

Settings come from the environment (`__` separates sections, e.g. `Ml__BaseUrl`), user-secrets or `.env`, never from source.

**API**

| Setting | Default | Purpose |
|---|---|---|
| `ConnectionStrings__Metaspatial` | none | PostgreSQL connection |
| `Database__MigrateOnStartup` | `false` (`true` in the containers) | Apply migrations and seed on start |
| `Seed__Demo` / `Seed__DemoPassword` | `false` / none | Fictional demo companies |
| `Demo__OneClick` | `false` | Showcase mode: one-click demo sign-in |
| `Setup__Code` / `Setup__RequireCode` | generated / `true` | First-run setup code |
| `DataProtection__KeysPath` | set in the containers | Where session keys are kept (required in Production) |
| `ReverseProxy__Enabled` | `false` (`true` in the containers) | Trust forwarded headers from the proxy in front |
| `Simulation__HostEnabled` | `true` | Background simulation clock |
| `Simulation__AutoPauseMinutes` | `10` | Pause the demo clock when nobody is watching |
| `ANTHROPIC_API_KEY` | none | Optional Claude directive reader and copilot writer |
| `Ml__BaseUrl` / `Ml__InternalToken` | none | ML service address and shared token |
| `Ml__BearerToken` | none | Extra `Authorization` token for an ML host with its own access control |
| `Ml__TimeoutSeconds` | `120` | Per-attempt timeout for ML requests |
| `PORT` | `8080` | Listening port of the single-container image (set by Render) |

**ML service**

| Setting | Default | Purpose |
|---|---|---|
| `ML_INTERNAL_TOKEN` | none | Shared token (24+ characters); without it every `/v1` route returns 503 |
| `ML_PORT` (`.env`) / `PORT` | `8090` | Loopback port in compose / listening port on a host |
| `ML_EMBED_BATCH` | `32` | Texts per embedding call (use `4` on 512 MB hosts) |
| `ML_RERANK_BATCH` | `64` | Passages per reranking call (use `4` on 512 MB hosts) |
| `ML_MAX_CONCURRENT` | unlimited | Requests computed at once; `1` queues them on small hosts |

The production rules and backup/restore are in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).

---

## Tests

```bash
dotnet test                       # 172 backend tests; Testcontainers starts PostgreSQL + pgvector in Docker
docker build --target test ml     # 52 ML service tests (pytest) inside Docker
ML_TEST_URL=http://127.0.0.1:8090 ML_TEST_TOKEN=<token> \
  dotnet test --filter "DemandIntelligence|Optimization|ControlTower|Knowledge|RiskSimulation"
                                  # the 39 AI tests against the real ML service instead of the scripted double
cd web && npm test                # Vitest unit tests
cd web && npx tsc -b              # type check
cd web && npm run lint            # oxlint
cd web && npm run e2e             # Playwright against the demo stack (API :5081 with Seed__Demo=true,
                                  #   Demo__OneClick=false, and npm run dev:demo)
cd web && npm run e2e:fresh       # Playwright first-run journey against an empty throwaway install
                                  #   (API :5082 with Seed__Demo=false, Setup__Code=<code>, Setup__RequireCode=true;
                                  #   npm run dev:fresh; E2E_SETUP_CODE=<code>). Never point it at real data.
```

What is tested, the latest results and what is not yet verified: [docs/TESTING_AND_VERIFICATION.md](docs/TESTING_AND_VERIFICATION.md).

---

## Further documentation

| Document | Contents |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Design, module internals and the 45 architecture decision records |
| [docs/AI_ARCHITECTURE.md](docs/AI_ARCHITECTURE.md) | The AI chain, with links to each feature's document |
| [docs/DEMAND_INTELLIGENCE.md](docs/DEMAND_INTELLIGENCE.md) | Forecast models, backtesting, metrics and explanations |
| [docs/OPTIMIZATION_ENGINE.md](docs/OPTIMIZATION_ENGINE.md) | Solver models, constraints and proof status |
| [docs/PREDICTIVE_DIGITAL_TWIN.md](docs/PREDICTIVE_DIGITAL_TWIN.md) | Monte Carlo risk simulation and twin overlays |
| [docs/AI_CONTROL_TOWER.md](docs/AI_CONTROL_TOWER.md) | The optimise step in directives |
| [docs/RAG_COPILOT.md](docs/RAG_COPILOT.md) | Knowledge Copilot: ingestion, retrieval, access control, injection defence, citations |
| [docs/AI_GOVERNANCE.md](docs/AI_GOVERNANCE.md) | Decision lineage and the model registry |
| [docs/API_REFERENCE.md](docs/API_REFERENCE.md) | Endpoints added by the AI features |
| [docs/AI_EXPANSION_AUDIT.md](docs/AI_EXPANSION_AUDIT.md) | Audit of the platform before the AI features were added |
| [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) | Production configuration, start-up checks, headers, backup and restore |
| [docs/DEPLOYMENT_GUIDE.md](docs/DEPLOYMENT_GUIDE.md) | Running the ML service, pgvector and optional Claude |
| [docs/TESTING_AND_VERIFICATION.md](docs/TESTING_AND_VERIFICATION.md) | Test coverage, latest results, and what is not yet verified |
| [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md) | What is built, test results, known issues |
| [web/README.md](web/README.md) | Frontend module map and conventions |
| `http://localhost:5080/api/docs` | Interactive API reference (Development) |
