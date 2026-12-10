import { useMemo, useState } from 'react'
import { AlertOctagon, AlertTriangle, Bookmark, CalendarClock, Clock3, ClipboardCheck, CloudLightning, Construction, PackageX, PauseCircle, PackageCheck, PackagePlus, RotateCcw, ShieldCheck, Truck, TrendingDown, Unplug } from 'lucide-react'
import { fmt } from '@/lib/format'
import { errorMessage } from '@/lib/api'
import type { SimulationEvent, SimulationEventKind } from '@/lib/types'
import { Segmented, Skeleton, cx } from '@/components/ui'
import { useSimLive } from './live'
import { useSimulationEvents } from './useSimulationLink'
import s from './simulation.module.css'

const ICONS: Record<SimulationEventKind, React.ReactNode> = {
  ShipmentDeparted: <Truck size={15} />,
  ShipmentDelivered: <PackageCheck size={15} />,
  ShipmentShortShipped: <AlertTriangle size={15} />,
  ShipmentCancelled: <AlertTriangle size={15} />,
  ShipmentPlanned: <CalendarClock size={15} />,
  SupplierReceipt: <PackagePlus size={15} />,
  StockLow: <TrendingDown size={15} />,
  StockCritical: <AlertTriangle size={15} />,
  Stockout: <AlertOctagon size={15} />,
  ClockReset: <RotateCcw size={15} />,
  NoVehicleAvailable: <Unplug size={15} />,
  AutoPaused: <PauseCircle size={15} />,
  ProposalExecuted: <ClipboardCheck size={15} />,
  DisruptionStarted: <CloudLightning size={15} />,
  DisruptionEnded: <ShieldCheck size={15} />,
  ShipmentDelayed: <Clock3 size={15} />,
  ShipmentHeld: <Construction size={15} />,
  SupplierReceiptMissed: <PackageX size={15} />,
  LinehaulHeld: <Construction size={15} />,
  CheckpointRestored: <Bookmark size={15} />,
}

type Filter = 'all' | 'attention'

/** Simulation activity: recent history from the API merged with events pushed live over the hub. */
export function ActivityFeed({ workspaceId, limit = 25 }: { workspaceId: string; limit?: number }) {
  const history = useSimulationEvents(workspaceId, true)
  const live = useSimLive(st => st.recent)
  const [filter, setFilter] = useState<Filter>('all')

  const events = useMemo(() => {
    const byId = new Map<string, SimulationEvent>()
    for (const e of [...(history.data ?? []), ...live]) byId.set(e.id, e)
    return [...byId.values()]
      .filter(e => filter === 'all' || e.severity !== 'Info')
      .sort((a, b) => b.occurredAt.localeCompare(a.occurredAt) || b.id.localeCompare(a.id))
      .slice(0, limit)
  }, [history.data, live, filter, limit])
  // Events that arrived over the live connection are highlighted as they appear.
  const pushed = useMemo(() => new Set(live.map(e => e.id)), [live])

  return (
    <div>
      <div style={{ padding: '10px 14px', borderBottom: '1px solid var(--border)' }}>
        <Segmented<Filter> label="Filter activity" value={filter} onChange={setFilter}
          options={[{ value: 'all', label: 'All' }, { value: 'attention', label: 'Needs attention' }]} />
      </div>
      {history.isPending ? (
        <div style={{ padding: 14, display: 'grid', gap: 10 }}>{Array.from({ length: 4 }).map((_, i) => <Skeleton key={i} h={34} />)}</div>
      ) : history.error ? (
        <div className={s.feedEmpty}>Could not load activity: {errorMessage(history.error)}</div>
      ) : events.length === 0 ? (
        <div className={s.feedEmpty}>
          {filter === 'all' ? 'No activity yet. Start the simulation clock to see shipments move and stock respond to demand.' : 'Nothing needs attention right now.'}
        </div>
      ) : (
        <ul className={s.feed} aria-label="Simulation activity">
          {events.map(e => (
            <li key={e.id} className={cx(s.feedItem, pushed.has(e.id) && s.feedNew)} data-severity={e.severity}>
              <span className={s.feedIcon} aria-hidden>{ICONS[e.kind]}</span>
              <div>
                <div className={s.feedTitle}>{e.title}</div>
                {e.detail && <div className={s.feedDetail}>{e.detail}</div>}
              </div>
              <time className={cx('mono', s.feedTime)} dateTime={e.occurredAt}>{fmt.short(e.occurredAt)}</time>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
