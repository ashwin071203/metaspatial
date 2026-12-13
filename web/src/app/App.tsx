import { lazy, Suspense, useEffect } from 'react'
import { createBrowserRouter, Navigate, Outlet, RouterProvider, useNavigate, useParams, useRouteError } from 'react-router'
import { MutationCache, QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MotionConfig } from 'motion/react'
import { AlertTriangle, Construction, Lock, SearchX } from 'lucide-react'
import { ApiError, errorMessage, onUnauthorized } from '@/lib/api'
import { useMe, useWorkspaceContext } from '@/lib/queries'
import { AppShell } from '@/components/shell/AppShell'
import { Button, EmptyState, Skeleton, TipProvider } from '@/components/ui'
import { Toaster, toast } from '@/components/ui/toast'
import { WorkspaceProvider, useWorkspace } from './workspace'
import { P } from '@/lib/permissions'
import { LoginPage } from '@/features/auth/LoginPage'
import { SetupPage } from '@/features/auth/SetupPage'
import { RegisterPage } from '@/features/auth/RegisterPage'
import { InvitePage } from '@/features/auth/InvitePage'
import { ResetPasswordPage } from '@/features/auth/ResetPasswordPage'

const TwinPage = lazy(() => import('@/features/twin/TwinPage'))
const OverviewPage = lazy(() => import('@/features/overview/OverviewPage'))
const InventoryPage = lazy(() => import('@/features/inventory/InventoryPage'))
const AdminPage = lazy(() => import('@/features/admin/AdminPage'))
const AuditPage = lazy(() => import('@/features/admin/AuditPage'))
const CommandPage = lazy(() => import('@/features/directives/CommandPage'))
const ApprovalsPage = lazy(() => import('@/features/approvals/ApprovalsPage'))
const ScenarioStudioPage = lazy(() => import('@/features/scenarios/ScenarioStudioPage'))
const DemandIntelligencePage = lazy(() => import('@/features/intelligence/DemandIntelligencePage'))
const OptimizationPage = lazy(() => import('@/features/intelligence/OptimizationPage'))
const RiskSimulationPage = lazy(() => import('@/features/intelligence/RiskSimulationPage'))
const CopilotPage = lazy(() => import('@/features/knowledge/CopilotPage'))
const ProcurementPage = lazy(() => import('@/features/operations/ProcurementPage'))
const LogisticsPage = lazy(() => import('@/features/operations/LogisticsPage'))
const FinancePage = lazy(() => import('@/features/operations/FinancePage'))
const DriverPage = lazy(() => import('@/features/tracking/DriverPage'))
const MasterDataPage = lazy(() => import('@/features/masterdata/MasterDataPage'))

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: (count, err) => !(err instanceof ApiError && err.status < 500) && count < 2,
      refetchOnWindowFocus: false,
    },
  },
  // Forms that show their own errors inline opt out with meta: { silent: true }.
  mutationCache: new MutationCache({ onError: (err, _v, _c, m) => { if (!m.meta?.silent) toast.error('Action failed', errorMessage(err)) } }),
})

function SessionWatcher() {
  const navigate = useNavigate()
  useEffect(() => onUnauthorized(() => {
    queryClient.setQueryData(['me'], null)
    toast.info('Session ended', 'Please sign in again.')
    navigate('/login', { replace: true })
  }), [navigate])
  return <Outlet />
}

function RequireSession() {
  const { data: me, isPending, error } = useMe()
  if (isPending) return <FullScreenLoader />
  if (error) return <FatalError error={error} />
  if (!me) return <Navigate to="/login" replace />
  return <Outlet />
}

function HomeRedirect() {
  const { data: me } = useMe()
  const first = me?.memberships[0]
  if (!first) return <EmptyState icon={<Lock size={20} />} title="No workspace access">Ask a workspace administrator to invite you.</EmptyState>
  return <Navigate to={`/w/${first.workspaceId}/twin`} replace />
}

function WorkspaceLayout() {
  const { workspaceId = '' } = useParams()
  const { data: ctx, error, isPending } = useWorkspaceContext(workspaceId)
  if (isPending) return <FullScreenLoader />
  if (error) {
    if (error instanceof ApiError && (error.status === 404 || error.status === 400))
      return <Centered><EmptyState icon={<SearchX size={20} />} title="Workspace not found" action={<Button onClick={() => (window.location.href = '/')}>Go to my workspace</Button>}>
        It does not exist or you are not a member.</EmptyState></Centered>
    return <FatalError error={error} />
  }
  return <WorkspaceProvider ctx={ctx}><AppShell /></WorkspaceProvider>
}

/** Route guard: a UX convenience only — the API enforces the same permission on every request. */
function Guard({ permission, children, simulatedOnly }: { permission: string; children: React.ReactNode; simulatedOnly?: boolean }) {
  const { can, ctx } = useWorkspace()
  if (simulatedOnly && !ctx.isSimulated)
    return <Centered><EmptyState icon={<Construction size={20} />} title="Not available in live workspaces yet">This module still runs on the simulation engine, so it only appears in the demo workspace. It is being rebuilt to work from your recorded operations.</EmptyState></Centered>
  if (!can(permission))
    return <Centered><EmptyState icon={<Lock size={20} />} title="You don't have access to this area">Your role does not include the <span className="mono">{permission}</span> permission. Ask a workspace administrator if you need it.</EmptyState></Centered>
  return <Suspense fallback={<PageLoader />}>{children}</Suspense>
}

function WorkspaceIndex() {
  const { can } = useWorkspace()
  const target = can(P.networkRead) ? 'twin' : can(P.overviewRead) ? 'overview' : can(P.membersRead) ? 'admin' : 'audit'
  return <Navigate to={target} replace />
}

const router = createBrowserRouter([
  {
    element: <SessionWatcher />,
    errorElement: <RouteError />,
    children: [
      { path: '/login', element: <LoginPage /> },
      { path: '/setup', element: <SetupPage /> },
      { path: '/register', element: <RegisterPage /> },
      { path: '/invite/:token', element: <InvitePage /> },
      { path: '/reset-password', element: <ResetPasswordPage /> },
      // The driver's phone: no account, the link's token is the credential. Only this path may ask for a location (Permissions-Policy).
      { path: '/track', element: <Suspense fallback={<FullScreenLoader />}><DriverPage /></Suspense> },
      {
        element: <RequireSession />,
        children: [
          { path: '/', element: <HomeRedirect /> },
          {
            path: '/w/:workspaceId',
            element: <WorkspaceLayout />,
            children: [
              { index: true, element: <WorkspaceIndex /> },
              { path: 'twin', element: <Guard permission={P.networkRead}><TwinPage /></Guard> },
              { path: 'overview', element: <Guard permission={P.overviewRead}><OverviewPage /></Guard> },
              { path: 'command', element: <Guard permission={P.agentsRead}><CommandPage /></Guard> },
              { path: 'approvals', element: <Guard permission={P.agentsRead}><ApprovalsPage /></Guard> },
              { path: 'scenarios', element: <Guard permission={P.networkRead}><ScenarioStudioPage /></Guard> },
              { path: 'intelligence', element: <Guard permission={P.intelligenceRead}><DemandIntelligencePage /></Guard> },
              { path: 'optimization', element: <Guard permission={P.intelligenceRead}><OptimizationPage /></Guard> },
              { path: 'simulation', element: <Guard permission={P.intelligenceRead}><RiskSimulationPage /></Guard> },
              { path: 'copilot', element: <Guard permission={P.knowledgeRead}><CopilotPage /></Guard> },
              { path: 'inventory', element: <Guard permission={P.inventoryRead}><InventoryPage /></Guard> },
              { path: 'procurement', element: <Guard permission={P.procurementRead}><ProcurementPage /></Guard> },
              { path: 'logistics', element: <Guard permission={P.logisticsRead}><LogisticsPage /></Guard> },
              { path: 'finance', element: <Guard permission={P.financeRead}><FinancePage /></Guard> },
              { path: 'master-data', element: <Guard permission={P.networkRead}><MasterDataPage /></Guard> },
              { path: 'admin', element: <Guard permission={P.membersRead}><AdminPage /></Guard> },
              { path: 'audit', element: <Guard permission={P.auditRead}><AuditPage /></Guard> },
              { path: '*', element: <Navigate to="twin" replace /> },
            ],
          },
        ],
      },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
])

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <MotionConfig reducedMotion="user">
        <TipProvider>
          <RouterProvider router={router} />
          <Toaster />
        </TipProvider>
      </MotionConfig>
    </QueryClientProvider>
  )
}

function Centered({ children }: { children: React.ReactNode }) {
  return <div style={{ display: 'grid', placeItems: 'center', minHeight: '60vh' }}>{children}</div>
}

function FullScreenLoader() {
  return (
    <div style={{ display: 'grid', placeItems: 'center', height: '100%' }} role="status" aria-label="Loading">
      <div style={{ display: 'grid', gap: 10, width: 220 }}><Skeleton h={10} w="60%" /><Skeleton h={10} /><Skeleton h={10} w="80%" /></div>
    </div>
  )
}

function PageLoader() {
  return (
    <div style={{ padding: 28, display: 'grid', gap: 14 }} role="status" aria-label="Loading page">
      <Skeleton h={26} w={260} /><Skeleton h={14} w={420} />
      <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill,minmax(220px,1fr))', gap: 14, marginTop: 10 }}>
        {Array.from({ length: 6 }).map((_, i) => <Skeleton key={i} h={110} />)}
      </div>
    </div>
  )
}

function FatalError({ error }: { error: unknown }) {
  return <Centered><EmptyState icon={<AlertTriangle size={20} />} title="Something went wrong" action={<Button onClick={() => window.location.reload()}>Reload</Button>}>{errorMessage(error)}</EmptyState></Centered>
}

function RouteError() {
  const error = useRouteError()
  return <FatalError error={error} />
}
