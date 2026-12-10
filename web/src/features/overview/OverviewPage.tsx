import { Link, useParams } from 'react-router'
import { motion } from 'motion/react'
import { ArrowUpRight } from 'lucide-react'
import { useNetwork, useOverview } from '@/lib/queries'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import { Badge, EmptyState, Meter, Panel, Skeleton, type Tone } from '@/components/ui'
import { ActivityFeed } from '@/features/simulation/ActivityFeed'
import { KpiTile } from './KpiStrip'
import s from './overview.module.css'

const healthTone: Record<string, Tone> = { healthy: 'success', warning: 'warning', critical: 'danger' }

export default function OverviewPage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const overview = useOverview(workspaceId)
  const network = useNetwork(workspaceId, can(P.networkRead))

  if (overview.error) return <EmptyState title="Could not load the overview">{errorMessage(overview.error)}</EmptyState>

  return (
    <div className={s.page}>
      <header className={s.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Executive overview</h1>
          <p>Every figure is computed live from workspace records. Hover the info icon to see the exact formula, or open a tile to see the records behind it.</p>
        </div>
        {ctx.isSimulated ? <Badge tone="live" dot>Simulated · {fmt.dateTime(overview.data?.simulationTime ?? ctx.simulationTime)}</Badge> : <Badge tone="success" dot>Live data</Badge>}
      </header>

      <div className={s.grid}>
        {overview.isPending
          ? Array.from({ length: 6 }).map((_, i) => <Skeleton key={i} h={118} />)
          : overview.data.kpis.map((k, i) => (
            <motion.div key={k.key} initial={{ opacity: 0, y: 8 }} animate={{ opacity: 1, y: 0 }} transition={{ delay: i * 0.04, duration: 0.3 }}>
              <KpiTile kpi={k} />
            </motion.div>
          ))}
      </div>

      <div className={s.cols}>
        {can(P.networkRead) && (
          <Panel title="Sites" subtitle="Utilization, stock value and stock health per site" flush
            actions={<Link to={`/w/${workspaceId}/twin`} style={{ fontSize: 'var(--fs-xs)', display: 'inline-flex', gap: 4, alignItems: 'center' }}>Open twin <ArrowUpRight size={13} /></Link>}>
            {network.isPending ? <div style={{ padding: 16 }}><Skeleton h={120} /></div> : network.data?.warehouses.map(w => (
              <div key={w.id} className={s.whRow}>
                <div className={s.whName}><strong>{w.name}</strong><small className="mono">{w.code} · {w.kind}</small></div>
                <Meter value={w.utilization} label={`${w.code} utilization`} />
                <span className="mono" style={{ textAlign: 'right' }}>{fmt.inrCompact(w.inventoryValue)}</span>
                <span style={{ textAlign: 'right' }}><Badge tone={healthTone[w.health]} dot>{w.criticalCount ? `${w.criticalCount} critical` : w.health}</Badge></span>
              </div>
            ))}
          </Panel>
        )}
        {can(P.networkRead) && (
          <Panel title="Live activity" subtitle="Shipments, supplier receipts and stock alerts from the simulation" flush>
            <ActivityFeed workspaceId={workspaceId} limit={12} />
          </Panel>
        )}
      </div>

      <Panel title="How to read these numbers" subtitle="Definitions used across METASPATIAL">
          <div style={{ display: 'grid', gap: 18, gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))' }}>
            {overview.data?.kpis.map(k => (
              <div key={k.key} style={{ display: 'grid', gap: 6 }}>
                <strong style={{ fontSize: 'var(--fs-sm)' }}>{k.label}</strong>
                <div className={s.formula}>{k.formula}</div>
                <div className={s.explain}>{k.explanation}</div>
              </div>
            ))}
          </div>
        </Panel>
    </div>
  )
}
