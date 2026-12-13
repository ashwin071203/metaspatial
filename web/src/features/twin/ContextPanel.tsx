import { Link, useParams } from 'react-router'
import { AnimatePresence, motion } from 'motion/react'
import { ArrowRight, Boxes, DoorOpen, Route, Truck, Warehouse as WarehouseIcon, X } from 'lucide-react'
import type { NetworkSnapshot, Shipment, WarehouseDetail, WarehouseSummary } from '@/lib/types'
import { fmt, titleCase } from '@/lib/format'
import { useWarehouse } from '@/lib/queries'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import { Badge, Button, Meter, Skeleton, type Tone } from '@/components/ui'
import { byId } from './geo'
import { ago, distanceKm, gpsState, journeyProgress } from '@/features/tracking/gps'
import { useSimNow } from '@/features/simulation/live'
import { useTwin } from './store'
import s from './twin.module.css'

const healthTone: Record<string, Tone> = { healthy: 'success', warning: 'warning', critical: 'danger' }
const shipTone: Record<string, Tone> = { InTransit: 'info', Delayed: 'warning', Planned: 'neutral', Loading: 'neutral', Delivered: 'success', Cancelled: 'danger' }
const stockTone: Record<string, Tone> = { Healthy: 'success', Low: 'warning', Critical: 'danger', Stockout: 'danger' }

export function ContextPanel({ data }: { data: NetworkSnapshot }) {
  const selection = useTwin(st => st.selection)
  const key = selection ? `${selection.kind}-${selection.id}` : 'network'
  return (
    <aside className={s.panel} aria-label="Selection details">
      <AnimatePresence mode="wait" initial={false}>
        <motion.div key={key} className={s.panelInner} initial={{ opacity: 0, x: 12 }} animate={{ opacity: 1, x: 0 }} exit={{ opacity: 0, x: -8 }}
          transition={{ duration: 0.18, ease: [0.2, 0.8, 0.2, 1] }}>
          {!selection && <NetworkSummary data={data} />}
          {selection?.kind === 'warehouse' && <WarehousePanel id={selection.id} />}
          {selection?.kind === 'zone' && <ZonePanel warehouseId={selection.warehouseId} zoneId={selection.id} />}
          {selection?.kind === 'shipment' && <ShipmentPanel data={data} id={selection.id} />}
          {selection?.kind === 'lane' && <LanePanel data={data} id={selection.id} />}
        </motion.div>
      </AnimatePresence>
    </aside>
  )
}

function Head({ icon, eyebrow, title, badge }: { icon: React.ReactNode; eyebrow: string; title: string; badge?: React.ReactNode }) {
  const select = useTwin(st => st.select)
  return (
    <header className={s.pHead}>
      <div className={s.pIcon}>{icon}</div>
      <div style={{ minWidth: 0, flex: 1 }}>
        <div className="eyebrow">{eyebrow}</div>
        <h2 className={s.pTitle}>{title}</h2>
        {badge && <div style={{ marginTop: 8 }}>{badge}</div>}
      </div>
      <Button variant="ghost" size="sm" iconOnly icon={<X size={15} />} aria-label="Clear selection" onClick={() => select(null)} />
    </header>
  )
}

function Stat({ label, value, mono }: { label: string; value: React.ReactNode; mono?: boolean }) {
  return <div className={s.stat}><span>{label}</span><strong className={mono ? 'mono' : undefined}>{value}</strong></div>
}

function NetworkSummary({ data }: { data: NetworkSnapshot }) {
  const select = useTwin(st => st.select)
  const moving = data.shipments.filter(x => x.status === 'InTransit' || x.status === 'Delayed')
  return (
    <>
      <header className={s.pHead}>
        <div className={s.pIcon}><Route size={18} /></div>
        <div><div className="eyebrow">Network</div><h2 className={s.pTitle}>South India distribution</h2></div>
      </header>
      <p className={s.pText}>Select a site, lane or vehicle to inspect it. Double-click a site to walk inside.</p>
      <section className={s.pSection}>
        <div className={s.pSectionTitle}>Sites</div>
        {data.warehouses.map(w => (
          <button key={w.id} className={s.rowBtn} onClick={() => select({ kind: 'warehouse', id: w.id })}>
            <span className={s.dot} style={{ background: `var(--${w.health === 'healthy' ? 'success' : w.health === 'warning' ? 'warning' : 'danger'})` }} />
            <span className={s.rowMain}><strong>{w.city}</strong><small className="mono">{w.code} · {w.kind}</small></span>
            <span className={s.rowMeter}><Meter value={w.utilization} label={`${w.code} utilization`} /></span>
            <span className={s.rowVal}>{fmt.percent(w.utilization, 0)}</span>
          </button>
        ))}
      </section>
      <section className={s.pSection}>
        <div className={s.pSectionTitle}>Moving now <span className="muted">· {moving.length}</span></div>
        {moving.map(sh => <ShipmentRow key={sh.id} sh={sh} warehouses={byId(data.warehouses)} />)}
      </section>
    </>
  )
}

function ShipmentRow({ sh, warehouses }: { sh: Shipment; warehouses: Map<string, WarehouseSummary> }) {
  const select = useTwin(st => st.select)
  const progress = journeyProgress(sh, useSimNow(1000), warehouses)
  return (
    <button className={s.rowBtn} onClick={() => select({ kind: 'shipment', id: sh.id })}>
      <Truck size={14} color={sh.status === 'Delayed' ? 'var(--warning)' : 'var(--accent-300)'} />
      <span className={s.rowMain}>
        <strong className="mono">{sh.number}</strong>
        <small>{warehouses.get(sh.originWarehouseId)?.city} → {warehouses.get(sh.destinationWarehouseId)?.city}</small>
      </span>
      <span className={s.rowMeter}><Meter value={progress} tone={sh.status === 'Delayed' ? 'warning' : 'accent'} label="Journey progress" /></span>
      <span className={s.rowVal}>{fmt.time(sh.eta)}</span>
    </button>
  )
}

function WarehousePanel({ id }: { id: string }) {
  const { workspaceId } = useParams()
  const { can } = useWorkspace()
  const { data, isPending, error } = useWarehouse(workspaceId!, id)
  const { mode, enterWarehouse, exitWarehouse } = useTwin()
  if (isPending) return <PanelSkeleton />
  if (error || !data) return <p className={s.pText}>Could not load this site.</p>
  const w = data.summary
  return (
    <>
      <Head icon={<WarehouseIcon size={18} />} eyebrow={`${w.kind} · ${w.code}`} title={w.name}
        badge={<Badge tone={healthTone[w.health]} dot>{w.health}</Badge>} />
      <div className={s.actions}>
        {mode === 'network'
          ? <Button variant="primary" size="sm" icon={<DoorOpen size={14} />} onClick={() => enterWarehouse(w.id)}>Walk inside</Button>
          : <Button size="sm" onClick={exitWarehouse}>Back to network</Button>}
        {can(P.inventoryRead) && <Link to={`/w/${workspaceId}/inventory?warehouseId=${w.id}`}><Button size="sm" variant="ghost" icon={<Boxes size={14} />}>Inventory</Button></Link>}
      </div>
      <div className={s.stats}>
        <Stat label="Utilization" value={fmt.percent(w.utilization)} />
        <Stat label="Stock value" value={fmt.inrCompact(w.inventoryValue)} />
        <Stat label="Used / capacity" value={`${fmt.m3(w.usedM3)} / ${fmt.m3(w.capacityM3)}`} />
        <Stat label="Docks" value={w.dockCount} />
        <Stat label="Critical SKUs" value={<span style={{ color: w.criticalCount ? 'var(--danger)' : undefined }}>{w.criticalCount}</span>} />
        <Stat label="Low SKUs" value={<span style={{ color: w.lowCount ? 'var(--warning)' : undefined }}>{w.lowCount}</span>} />
      </div>
      <ZonesList detail={data} />
      <AtRisk detail={data} />
      <section className={s.pSection}>
        <div className={s.pSectionTitle}>Inbound <span className="muted">· {data.inbound.length}</span> &nbsp; Outbound <span className="muted">· {data.outbound.length}</span></div>
        {[...data.inbound, ...data.outbound].map(sh => (
          <div key={sh.id} className={s.kv}><span className="mono">{sh.number}</span><Badge tone={shipTone[sh.status]}>{titleCase(sh.status)}</Badge><span className="muted">ETA {fmt.short(sh.eta)}</span></div>
        ))}
        {!data.inbound.length && !data.outbound.length && <p className={s.pText}>No active movements at this site.</p>}
      </section>
    </>
  )
}

function ZonesList({ detail }: { detail: WarehouseDetail }) {
  const select = useTwin(st => st.select)
  return (
    <section className={s.pSection}>
      <div className={s.pSectionTitle}>Storage zones</div>
      {detail.zones.filter(z => z.kind === 'Storage').map(z => (
        <button key={z.id} className={s.rowBtn} onClick={() => select({ kind: 'zone', id: z.id, warehouseId: detail.summary.id })}>
          <span className={s.rowMain}><strong>{z.category}</strong><small className="mono">{z.code} · {z.skuCount} SKUs{z.atRiskCount ? ` · ${z.atRiskCount} at risk` : ''}</small></span>
          <span className={s.rowMeter}><Meter value={z.utilization} label={`${z.category} utilization`} /></span>
          <span className={s.rowVal}>{fmt.percent(z.utilization, 0)}</span>
        </button>
      ))}
    </section>
  )
}

function AtRisk({ detail }: { detail: WarehouseDetail }) {
  if (!detail.atRisk.length) return null
  return (
    <section className={s.pSection}>
      <div className={s.pSectionTitle}>Stock at risk</div>
      <table className={s.miniTable}>
        <thead><tr><th>SKU</th><th>Avail.</th><th>Cover</th><th /></tr></thead>
        <tbody>
          {detail.atRisk.map(r => (
            <tr key={r.balanceId}>
              <td><div className="mono">{r.sku}</div><small className="muted">{r.productName}</small></td>
              <td className="mono">{fmt.number(r.available)}</td>
              <td className="mono">{fmt.days(r.daysOfCover)}</td>
              <td><Badge tone={stockTone[r.status]}>{r.status}</Badge></td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  )
}

function ZonePanel({ warehouseId, zoneId }: { warehouseId: string; zoneId: string }) {
  const { workspaceId } = useParams()
  const { data } = useWarehouse(workspaceId!, warehouseId)
  const zone = data?.zones.find(z => z.id === zoneId)
  if (!data || !zone) return <PanelSkeleton />
  const risky = data.atRisk.filter(r => r.category === zone.category)
  return (
    <>
      <Head icon={<Boxes size={18} />} eyebrow={`${data.summary.code} · Zone ${zone.code}`} title={zone.name}
        badge={zone.atRiskCount ? <Badge tone="warning" dot>{zone.atRiskCount} SKUs at risk</Badge> : <Badge tone="success" dot>Healthy</Badge>} />
      <div className={s.stats}>
        <Stat label="Utilization" value={fmt.percent(zone.utilization)} />
        <Stat label="Used / capacity" value={`${fmt.m3(zone.usedM3)} / ${fmt.m3(zone.capacityM3)}`} />
        <Stat label="Type" value={zone.kind} />
        <Stat label="SKUs slotted" value={zone.skuCount} />
      </div>
      {risky.length > 0 && <AtRisk detail={{ ...data, atRisk: risky }} />}
    </>
  )
}

const gpsLabel = { live: 'GPS live', lost: 'GPS signal lost', stopped: 'GPS stopped' } as const
const gpsTone: Record<keyof typeof gpsLabel, Tone> = { live: 'success', lost: 'warning', stopped: 'neutral' }

/** Says plainly whether the truck's place on the map was measured or worked out. */
function PositionSource({ sh, destination }: { sh: Shipment; destination?: WarehouseSummary }) {
  const { ctx } = useWorkspace()
  if (ctx.isSimulated || (sh.status !== 'InTransit' && sh.status !== 'Delayed')) return null
  if (!sh.gps) return (
    <p className={s.notice} style={{ marginTop: 14 }}><strong>Estimated position.</strong> Worked out from the departure time and ETA, not GPS. To track this trip, create its GPS link on the Logistics page.</p>
  )
  const state = gpsState(sh.gps)
  return (
    <section className={s.pSection} style={{ marginTop: 14 }}>
      <div className={s.pSectionTitle}>Position <Badge tone={gpsTone[state]} dot pulse={state === 'live'}>{gpsLabel[state]}</Badge></div>
      <div className={s.stats}>
        <Stat label="Last seen" value={ago(sh.gps.recordedAt)} />
        <Stat label="Speed" value={sh.gps.speedKmh === null ? '—' : `${fmt.number(Math.round(sh.gps.speedKmh))} km/h`} />
        <Stat label="Accuracy" value={`± ${fmt.number(Math.round(sh.gps.accuracyM))} m`} />
        <Stat label="To go, straight line" value={destination ? fmt.km(Math.round(distanceKm(sh.gps, destination))) : '—'} />
      </div>
      {state !== 'live' && <p className={s.pText}>This is the last known position. The truck may have moved since.</p>}
    </section>
  )
}

function ShipmentPanel({ data, id }: { data: NetworkSnapshot; id: string }) {
  const now = useSimNow(1000)
  const sh = data.shipments.find(x => x.id === id)
  const wh = byId(data.warehouses)
  if (!sh) return <p className={s.pText}>This shipment is no longer active.</p>
  const progress = journeyProgress(sh, now, wh)
  const lane = data.lanes.find(l => l.id === sh.laneId)
  return (
    <>
      <Head icon={<Truck size={18} />} eyebrow="Shipment" title={sh.number} badge={<Badge tone={shipTone[sh.status]} dot pulse={sh.status === 'InTransit'}>{titleCase(sh.status)}</Badge>} />
      <div className={s.journey}>
        <div><small className="muted">From</small><strong>{wh.get(sh.originWarehouseId)?.city}</strong></div>
        <ArrowRight size={16} color="var(--muted)" />
        <div style={{ textAlign: 'right' }}><small className="muted">To</small><strong>{wh.get(sh.destinationWarehouseId)?.city}</strong></div>
      </div>
      <Meter value={progress} tone={sh.status === 'Delayed' ? 'warning' : 'highlight'} label="Journey progress" />
      <div className={s.stats} style={{ marginTop: 14 }}>
        <Stat label="Progress" value={fmt.percent(progress, 0)} />
        <Stat label="ETA" value={fmt.short(sh.eta)} mono />
        <Stat label="Departed" value={sh.departedAt ? fmt.short(sh.departedAt) : 'Not yet'} mono />
        <Stat label="Vehicle" value={sh.vehicleRegistration} mono />
        <Stat label="Units" value={fmt.number(sh.units)} />
        <Stat label="Cargo value" value={fmt.inrCompact(sh.value)} />
        <Stat label="Load" value={`${fmt.decimal(sh.loadM3)} m³`} />
        <Stat label="Corridor" value={lane?.corridor ?? '—'} />
      </div>
      <PositionSource sh={sh} destination={wh.get(sh.destinationWarehouseId)} />
      {sh.status === 'Delayed' && <p className={s.notice}>This shipment is running behind its committed ETA.</p>}
    </>
  )
}

function LanePanel({ data, id }: { data: NetworkSnapshot; id: string }) {
  const lane = data.lanes.find(l => l.id === id)
  const wh = byId(data.warehouses)
  if (!lane) return null
  const ships = data.shipments.filter(x => x.laneId === id)
  return (
    <>
      <Head icon={<Route size={18} />} eyebrow={`Lane · ${lane.corridor}`} title={`${wh.get(lane.originWarehouseId)?.city} ↔ ${wh.get(lane.destinationWarehouseId)?.city}`}
        badge={lane.isDisrupted ? <Badge tone="danger" dot>Disrupted</Badge> : <Badge tone="success" dot>Open</Badge>} />
      <div className={s.stats}>
        <Stat label="Road distance" value={fmt.km(lane.distanceKm)} />
        <Stat label="Truck transit" value={fmt.hours(lane.transitHours)} />
        <Stat label="Active shipments" value={lane.activeShipments} />
      </div>
      <section className={s.pSection}>
        <div className={s.pSectionTitle}>Shipments on this lane</div>
        {ships.length ? ships.map(sh => <ShipmentRow key={sh.id} sh={sh} warehouses={wh} />) : <p className={s.pText}>No shipments on this lane.</p>}
      </section>
    </>
  )
}

function PanelSkeleton() {
  return <div style={{ display: 'grid', gap: 12 }}><Skeleton h={18} w="40%" /><Skeleton h={26} w="75%" /><Skeleton h={90} /><Skeleton h={160} /></div>
}
