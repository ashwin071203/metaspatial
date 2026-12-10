# METASPATIAL web client

React 19 + TypeScript single-page app, built with Vite. It talks to the METASPATIAL API under `/api/v1` and receives live updates over SignalR. In development, Vite proxies `/api` to the API. In production, nginx serves the build and proxies `/api`.

For what the product does and how to run the whole stack, see the [main README](../README.md).

## Commands

```bash
npm install
npm run dev          # http://localhost:5173 → API on :5080 (your app)
npm run dev:demo     # http://localhost:5174 → API on :5081 (demo-seeded, used by e2e)
npm run dev:fresh    # http://localhost:5175 → API on :5082 (empty install, used by e2e:fresh)
npm run build        # type check + production build into dist/
npm test             # Vitest unit tests
npm run lint         # oxlint
npm run e2e          # Playwright, demo stack
npm run e2e:fresh    # Playwright, first-run journey on an empty install
```

Set `METASPATIAL_API_URL` to point the dev server at any other API.

## Folder structure

The code is organised **by feature**: each screen of the app has one folder containing its page components, its API calls and its styles. Shared building blocks live outside `features/`.

```
web/
├── src/
│   ├── main.tsx                 Entry point: fonts, global styles, React Query, router
│   ├── app/                     Application frame
│   │   ├── App.tsx              All routes (public auth pages + /w/:workspaceId/<module>)
│   │   ├── workspace.tsx        Current workspace context: permissions, approval limit, live/demo flags
│   │   └── ui-store.ts          UI state shared across pages (Zustand)
│   │
│   ├── components/              Shared, feature-independent UI
│   │   ├── shell/               App layout: sidebar (nav.ts = module list + required permission),
│   │   │                        top bar, search, workspace switcher, account menu, logo
│   │   ├── ui/                  Buttons, badges, fields, Modal, toasts
│   │   └── table/               Shared table styles
│   │
│   ├── features/                One folder per module (see the table below)
│   │
│   ├── lib/                     Plumbing used everywhere
│   │   ├── api.ts               fetch wrapper: CSRF header, error types, session-expiry signal
│   │   ├── queries.ts           Shared React Query hooks (session, workspace context)
│   │   ├── types.ts             TypeScript shapes of API responses
│   │   ├── permissions.ts       Permission keys (must match the backend)
│   │   └── format.ts            Money (₹ lakh/crore), numbers, dates
│   │
│   ├── styles/                  tokens.css (colours, spacing, type) and global.css
│   └── test/setup.ts            Vitest setup
│
├── e2e/                         Playwright tests against the demo company
├── e2e-fresh/                   Playwright tests of first-run setup on an empty install
├── public/                      Static files (favicon)
├── index.html                   HTML shell
├── vite.config.ts               Dev server, API proxy per mode, test config
├── playwright*.config.ts        E2E configurations
├── Dockerfile                   Builds the app and serves it with nginx
├── nginx.conf                   SPA routing, /api proxy, caching
└── security-headers.conf        CSP and other headers included by nginx.conf
```

## Feature modules (`src/features/`)

| Folder | Screen(s) | Key files |
|---|---|---|
| `auth/` | Sign in (with the *Try the demo company* showcase), Register, first-run Setup, Invitation, Password reset, Change password | `LoginPage`, `RegisterPage`, `SetupPage`, `InvitePage`, `ResetPasswordPage`, `ChangePasswordDialog`, `NewPassword`, `api.ts` |
| `twin/` | **Operations Twin**: 3D network, warehouse walk-through, 2D fallback | `TwinPage` (page + WebGL handling), `NetworkScene`, `WarehouseScene`, `NetworkMap2D`, `ContextPanel`, `LiveTicker`, `PlanOverlay`, `ProposalGhosts`, `models.tsx` (3D models, effects), `geo.ts`, `quality.ts`, `store.ts` |
| `overview/` | **Executive Overview** KPIs | `OverviewPage`, `KpiStrip` |
| `directives/` | **Command**: write directives, see the agents' work and plans | `CommandPage`, `DirectiveView`, `AgentOutput`, `RiskTable`, `api.ts` |
| `approvals/` | **Approvals** queue and decisions | `ApprovalsPage`, `ApprovalsCount` (sidebar badge), `ProposalStatusBadge`, `api.ts` |
| `scenarios/` | **Scenario Studio**: what-ifs, side-by-side worlds, checkpoints | `ScenarioStudioPage`, `ScenarioResults`, `SplitWorld`, `LostSalesChart`, `api.ts` |
| `simulation/` | Simulation clock and live connection (used by the shell and twin) | `SimClock`, `ActivityFeed`, `live.ts`, `useSimulationLink.ts` |
| `inventory/` | **Inventory**: stock, movements, ledger, CSV import | `InventoryPage`, `api.ts` |
| `operations/` | **Procurement**, **Logistics**, **Finance** | `ProcurementPage`, `LogisticsPage`, `FinancePage`, `api.ts` |
| `masterdata/` | **Master data** forms and CSV import | `MasterDataPage`, `RecordForm`, `ImportDialog`, `fields.ts` (form definitions), `api.ts` |
| `admin/` | **Members & Roles**, **Audit Trail** | `AdminPage`, `MemberDialogs`, `AuditPage` |

## Conventions

- **Each feature owns its server calls** in its own `api.ts` (React Query hooks). Shared pieces come from `@/components` and `@/lib`. When one screen shows another module's data (for example the twin drawing pending proposals), it imports that module's `api.ts` or component instead of duplicating it.
- **Every page is lazy-loaded** (`app/App.tsx`), so each module downloads only when it is opened.
- **`@/`** is an alias for `src/`.
- **Styling** uses CSS Modules (`*.module.css`) and variables from `styles/tokens.css`. There is no CSS framework.
- **Permissions:** the sidebar (`components/shell/nav.ts`) and buttons hide what a role cannot use, but the server enforces every permission. The UI only mirrors it.
- **Tests** sit next to the code they test (`*.test.ts[x]`).
