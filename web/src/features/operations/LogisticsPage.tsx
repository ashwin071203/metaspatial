import { useState } from 'react'
import { useParams } from 'react-router'
import { Lock, MapPin, PackageCheck, Plus, Trash2, Truck, X } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt, titleCase } from '@/lib/format'
import { useNetwork } from '@/lib/queries'
import { useWorkspace } from '@/app/workspace'
import { Badge, Button, Field, Meter, Panel, Skeleton, cx, inputClass, selectClass, type Tone } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { Modal } from '@/components/ui/Modal'
import { LinkDialog, type SharedLink } from '@/features/admin/MemberDialogs'
import { ago, gpsState } from '@/features/tracking/gps'
import { useCancelShipment, useDispatch, useDispatchOptions, useLogistics, useShipmentStep, useTrackingLink, type LogisticsShipment } from './api'
import c from '@/features/directives/command.module.css'
import o from './ops.module.css'

const shipTone: Record<string, Tone> = { Planned: 'info', Loading: 'info', InTransit: 'live', Delayed: 'warning', Delivered: 'success', Cancelled: 'neutral' }
const vehicleTone: Record<string, Tone> = { Available: 'success', Loading: 'info', InTransit: 'live', Maintenance: 'warning' }

export default function LogisticsPage() {
  const { workspaceId = '' } = useParams()
  const { ctx } = useWorkspace()
  const q = useLogistics(workspaceId)

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Logistics</h1>
          <p>{ctx.isSimulated
            ? 'The fleet, lanes and shipments of the simulated network. Plan a truck between two sites and the simulation departs it on schedule, issuing stock when it leaves; nightly linehauls keep running alongside.'
            : 'Plan a truck between two sites, then record when it leaves (stock is issued from the origin) and when it arrives (stock is received at the destination). The truck stays where it delivered until its next trip.'}</p>
        </div>
        {q.data && (q.data.isLive ? <Badge tone="success" dot>Live · {fmt.dateTime(q.data.simulationTime)}</Badge>
          : <Badge tone="live" dot>Simulated · {fmt.dateTime(q.data.simulationTime)}</Badge>)}
      </header>

      {q.isPending ? <Panel><div className={c.pad}><Skeleton h={160} /></div></Panel>
        : q.error ? <Panel><div className={c.pad}>{errorMessage(q.error)}</div></Panel>
        : (
          <div className={c.layout}>
            <div className={c.side}>
              {q.data.canDispatch ? <DispatchForm w={workspaceId} />
                : <Panel title="Dispatch"><div className={c.locked}><Lock size={15} /><span>Planning and cancelling shipments needs the logistics.manage permission (Logistics Manager).</span></div></Panel>}
            </div>
            <div className={c.main} style={{ display: 'grid', gap: 16 }}>
              <Panel title="Open shipments" subtitle={`${q.data.openShipments.length} planned or on the road`} flush>
                {q.data.openShipments.length === 0 ? <div className={cx(c.pad, c.muted)}>Nothing planned or moving right now.</div>
                  : <ShipmentTable w={workspaceId} rows={q.data.openShipments} />}
              </Panel>
              <Panel title="Fleet" subtitle={`${q.data.vehicles.filter(v => v.free).length} of ${q.data.vehicles.length} trucks free`} flush>
                <div className={o.tableWrap}>
                  <table className={o.table}>
                    <thead><tr><th>Truck</th><th>Status</th><th>At</th><th>Assignment</th><th className={o.num}>Capacity</th><th className={o.num}>Cost / km</th></tr></thead>
                    <tbody>
                      {q.data.vehicles.map(v => (
                        <tr key={v.id}>
                          <td><strong>{v.registration}</strong><span className={o.sub}>{v.type} · home {v.homeCode}</span></td>
                          <td><Badge tone={v.free ? 'success' : vehicleTone[v.status] ?? 'neutral'}>{v.free ? 'Free' : v.status === 'Available' ? 'Reserved' : titleCase(v.status)}</Badge></td>
                          <td>{v.locationCode ?? 'On the road'}</td>
                          <td>{v.assignment ?? '—'}{v.returnsAt && <span className={o.sub}>back {fmt.short(v.returnsAt)}</span>}</td>
                          <td className={o.num}>{fmt.decimal(v.capacityM3)} m³</td>
                          <td className={o.num}>{fmt.inr(v.costPerKm)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </Panel>
              <Panel title="Lanes" subtitle="Trip cost is for the most expensive truck in the fleet, one way, tolls included" flush>
                <div className={o.tableWrap}>
                  <table className={o.table}>
                    <thead><tr><th>Lane</th><th>Corridor</th><th className={o.num}>Distance</th><th className={o.num}>Transit</th><th className={o.num}>Toll</th><th className={o.num}>Trip cost</th><th className={o.num}>Moving</th><th>Status</th></tr></thead>
                    <tbody>
                      {q.data.lanes.map(l => (
                        <tr key={l.id}>
                          <td><strong>{l.originCode} ↔ {l.destinationCode}</strong></td>
                          <td>{l.corridor}</td>
                          <td className={o.num}>{fmt.km(l.distanceKm)}</td>
                          <td className={o.num}>{fmt.hours(l.transitHours)}</td>
                          <td className={o.num}>{fmt.inr(l.toll)}</td>
                          <td className={o.num}>{fmt.inr(l.tripCostLargestTruck)}</td>
                          <td className={o.num}>{l.activeShipments}</td>
                          <td>{l.closed ? <Badge tone="danger" dot>Closed</Badge> : <Badge tone="success">Open</Badge>}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </Panel>
              <Panel title="Recently completed" subtitle="Last 30 delivered or cancelled" flush>
                {q.data.recentShipments.length === 0 ? <div className={cx(c.pad, c.muted)}>No completed shipments yet.</div>
                  : <ShipmentTable w={workspaceId} rows={q.data.recentShipments} />}
              </Panel>
            </div>
          </div>
        )}
    </div>
  )
}

function ShipmentTable({ w, rows }: { w: string; rows: LogisticsShipment[] }) {
  const cancel = useCancelShipment(w)
  const depart = useShipmentStep(w, 'depart')
  const deliver = useShipmentStep(w, 'deliver')
  const makeLink = useTrackingLink(w)
  const [link, setLink] = useState<SharedLink | null>(null)
  const [replacing, setReplacing] = useState<LogisticsShipment | null>(null)
  const createLink = (s: LogisticsShipment) => makeLink.mutate(s.id, {
    onSuccess: r => { setReplacing(null); setLink(trackingLink(s, r)) },
    onError: () => setReplacing(null),
  })
  return (
    <div className={o.tableWrap}>
      <LinkDialog link={link} onClose={() => setLink(null)} />
      <Modal open={!!replacing} onOpenChange={open => { if (!open) setReplacing(null) }} title="Replace the GPS link?"
        description={<>A link for {replacing?.number} already exists. A new one makes the old link stop working, so the driver has to open the new link and start sharing again.</>}
        footer={<>
          <Button onClick={() => setReplacing(null)}>Keep the current link</Button>
          <Button variant="primary" loading={makeLink.isPending} onClick={() => replacing && createLink(replacing)}>Create a new link</Button>
        </>} />
      <table className={o.table}>
        <thead><tr><th>Shipment</th><th>Truck</th><th>Status</th><th className={o.num}>Departs</th><th className={o.num}>ETA</th><th className={o.num}>Units</th><th className={o.num}>Value</th><th className={o.num}>Load</th><th className={o.num}>Trip cost</th><th /></tr></thead>
        <tbody>
          {rows.map(s => (
            <tr key={s.id}>
              <td><strong>{s.number}</strong><span className={o.sub}>{s.originCode} → {s.destinationCode}</span></td>
              <td>{s.vehicleRegistration}</td>
              <td><Badge tone={shipTone[s.status] ?? 'neutral'}>{s.status === 'InTransit' ? 'In transit' : s.status}</Badge>{s.tracking && <GpsNote t={s.tracking} />}</td>
              <td className={o.num}>{fmt.short(s.departedAt ?? s.plannedDeparture)}</td>
              <td className={o.num}>{fmt.short(s.deliveredAt ?? s.eta)}</td>
              <td className={o.num}>{fmt.number(s.units)}</td>
              <td className={o.num}>{fmt.inrCompact(s.value)}</td>
              <td className={o.num}>{fmt.percent(s.loadShare, 0)}</td>
              <td className={o.num}>{fmt.inr(s.tripCost)}</td>
              <td className={o.num} style={{ whiteSpace: 'nowrap' }}>
                {s.canDepart && (
                  <Button size="sm" icon={<Truck size={13} />} disabled={depart.isPending} aria-label={`Mark ${s.number} departed`}
                    onClick={() => depart.mutate(s.id, { onSuccess: () => toast.success(`${s.number} departed`, `Stock issued from ${s.originCode}.`) })}>
                    Departed
                  </Button>
                )}
                {s.canTrack && (
                  <Button size="sm" variant="ghost" icon={<MapPin size={13} />} disabled={makeLink.isPending} aria-label={`GPS link for ${s.number}`}
                    onClick={() => (s.tracking ? setReplacing(s) : createLink(s))}>
                    {s.tracking ? 'New GPS link' : 'GPS link'}
                  </Button>
                )}
                {s.canDeliver && (
                  <Button size="sm" variant="primary" icon={<PackageCheck size={13} />} disabled={deliver.isPending} aria-label={`Mark ${s.number} delivered`}
                    onClick={() => deliver.mutate(s.id, { onSuccess: () => toast.success(`${s.number} delivered`, `Stock received at ${s.destinationCode}.`) })}>
                    Delivered
                  </Button>
                )}
                {s.canCancel && (
                  <Button size="sm" variant="ghost" icon={<X size={13} />} disabled={cancel.isPending} aria-label={`Cancel ${s.number}`}
                    onClick={() => cancel.mutate(s.id, { onSuccess: () => toast.success(`${s.number} cancelled`), onError: err => toast.error('Not cancelled', errorMessage(err)) })}>
                    Cancel
                  </Button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function GpsNote({ t }: { t: NonNullable<LogisticsShipment['tracking']> }) {
  if (!t.lastSeenAt) return <span className={o.sub}>{t.state === 'Sharing' ? 'GPS: finding position' : 'GPS: driver not sharing yet'}</span>
  const state = gpsState({ sharing: t.state === 'Sharing', recordedAt: t.lastSeenAt })
  return <span className={o.sub}>{state === 'live' ? 'GPS live' : state === 'lost' ? 'GPS signal lost' : 'GPS stopped'} · seen {ago(t.lastSeenAt)}</span>
}

const trackingLink = (s: LogisticsShipment, r: { linkPath: string; expiresAt: string }): SharedLink => ({
  title: 'GPS tracking link', who: `the driver of ${s.vehicleRegistration}`, path: r.linkPath, expiresAt: r.expiresAt,
  purpose: 'They open it on their phone and press Start sharing. It stops working when the shipment is delivered.'
    + (window.location.protocol === 'https:' ? '' : ' Note: METASPATIAL is open here on an address that is not https. Phones only share their location with https sites, so this link will not work on a phone.'),
})

interface Line { productId: string; units: string }

function DispatchForm({ w }: { w: string }) {
  const { ctx } = useWorkspace()
  const network = useNetwork(w)
  const sites = network.data?.warehouses ?? []
  const [origin, setOrigin] = useState('')
  const originId = origin || sites.find(s => s.kind === 'Hub')?.id || ''
  const opts = useDispatchOptions(w, originId || null)
  const lanes = (opts.data?.lanes ?? []).filter(l => !l.closed)
  const destinations = lanes.map(l => l.originWarehouseId === originId
    ? { id: l.destinationWarehouseId, code: l.destinationCode, lane: l } : { id: l.originWarehouseId, code: l.originCode, lane: l })
  const [dest, setDest] = useState('')
  const destination = destinations.find(d => d.id === dest) ?? destinations[0]
  const [vehicle, setVehicle] = useState('')
  const trucks = opts.data?.freeVehicles ?? []
  const truck = trucks.find(t => t.id === vehicle) ?? trucks[0]
  const [depart, setDepart] = useState('1')
  const [lines, setLines] = useState<Line[]>([{ productId: '', units: '' }])
  const stock = opts.data?.stock ?? []
  const dispatch = useDispatch(w)

  const load = lines.reduce((sum, l) => sum + (stock.find(s => s.productId === l.productId)?.unitVolumeM3 ?? 0) * (Number(l.units) || 0), 0)
  const problems = lines.flatMap(l => {
    const s = stock.find(x => x.productId === l.productId)
    return s && Number(l.units) > s.dispatchable ? [`${s.sku}: only ${fmt.number(s.dispatchable)} dispatchable`] : []
  })
  const valid = lines.filter(l => l.productId && Number(l.units) > 0)
  const overCapacity = truck ? load > truck.capacityM3 : false

  const reset = (o2: string) => { setOrigin(o2); setDest(''); setVehicle(''); setLines([{ productId: '', units: '' }]) }
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (!destination || !truck) return
    dispatch.mutate({
      originWarehouseId: originId, destinationWarehouseId: destination.id, vehicleId: truck.id, departInHours: Number(depart),
      lines: valid.map(l => ({ productId: l.productId, units: Number(l.units) })), note: null,
    }, {
      onSuccess: s => { toast.success(`${s.number} planned`, `${s.originCode} → ${s.destinationCode}, departs ${fmt.short(s.plannedDeparture)}.`); setLines([{ productId: '', units: '' }]); setVehicle('') },
      onError: err => toast.error('Not dispatched', errorMessage(err)),
    })
  }

  return (
    <Panel title="Dispatch a truck" subtitle={ctx.isSimulated ? 'Plan a load; the simulation departs it on time if its lane is open' : 'Plan a load; mark it departed when it leaves'}>
      <form className={o.form} onSubmit={submit} aria-label="Dispatch a truck">
        <div className={o.row2}>
          <Field label="From" htmlFor="d-origin">
            <select id="d-origin" className={selectClass} value={originId} onChange={e => reset(e.target.value)}>
              {sites.map(s => <option key={s.id} value={s.id}>{s.code}</option>)}
            </select>
          </Field>
          <Field label="To" htmlFor="d-dest">
            <select id="d-dest" className={selectClass} value={destination?.id ?? ''} onChange={e => setDest(e.target.value)} disabled={destinations.length === 0}>
              {destinations.map(d => <option key={d.id} value={d.id}>{d.code} · {fmt.hours(d.lane.transitHours)}</option>)}
            </select>
          </Field>
        </div>
        {opts.isPending ? <Skeleton h={60} /> : (
          <>
            {destinations.length === 0 && <div className={o.warn}>No open lane from this site right now.</div>}
            <div className={o.row2}>
              <Field label="Truck" htmlFor="d-truck">
                <select id="d-truck" className={selectClass} value={truck?.id ?? ''} onChange={e => setVehicle(e.target.value)} disabled={trucks.length === 0}>
                  {trucks.map(t => <option key={t.id} value={t.id}>{t.registration} · {fmt.decimal(t.capacityM3)} m³</option>)}
                </select>
              </Field>
              <Field label="Depart in (hours)" htmlFor="d-depart">
                <input id="d-depart" className={inputClass} type="number" min={0} max={48} step={0.5} value={depart} onChange={e => setDepart(e.target.value)} />
              </Field>
            </div>
            {trucks.length === 0 && <div className={o.warn}>No free truck is standing at this site.</div>}
            <div className={o.lines}>
              {lines.map((l, i) => (
                <div key={i} className={o.line}>
                  <select className={selectClass} aria-label={`Product line ${i + 1}`} value={l.productId}
                    onChange={e => setLines(ls => ls.map((x, j) => j === i ? { ...x, productId: e.target.value } : x))}>
                    <option value="">Choose a product…</option>
                    {stock.filter(s => s.dispatchable > 0).map(s => <option key={s.productId} value={s.productId}>{s.sku} · {fmt.number(s.dispatchable)} free</option>)}
                  </select>
                  <input className={inputClass} type="number" min={1} aria-label={`Units for line ${i + 1}`} placeholder="Units" value={l.units}
                    onChange={e => setLines(ls => ls.map((x, j) => j === i ? { ...x, units: e.target.value } : x))} />
                  <Button type="button" variant="ghost" iconOnly icon={<Trash2 size={14} />} aria-label={`Remove line ${i + 1}`} disabled={lines.length === 1}
                    onClick={() => setLines(ls => ls.filter((_, j) => j !== i))} />
                </div>
              ))}
              <Button type="button" variant="ghost" size="sm" icon={<Plus size={13} />} disabled={lines.length >= 20}
                onClick={() => setLines(ls => [...ls, { productId: '', units: '' }])}>Add line</Button>
            </div>
            {truck && (
              <div className={o.loadBar}>
                <span>Load {load.toFixed(2)} of {fmt.decimal(truck.capacityM3)} m³</span>
                <Meter value={load / truck.capacityM3} label="Truck load" />
              </div>
            )}
            {problems.map(p => <div key={p} className={o.warn}>{p}</div>)}
            {overCapacity && <div className={o.warn}>The load is larger than the truck.</div>}
            {destination && truck && (
              <div className={o.hint}>Trip cost {fmt.inr(destination.lane.distanceKm * truck.costPerKm + destination.lane.toll)} one way · arrives {fmt.hours(destination.lane.transitHours)} after departure.</div>
            )}
          </>
        )}
        <div className={o.formFoot}>
          <span>{valid.length} line{valid.length === 1 ? '' : 's'}</span>
          <Button type="submit" variant="primary" icon={<Truck size={14} />}
            disabled={!destination || !truck || valid.length === 0 || problems.length > 0 || overCapacity || dispatch.isPending}>
            {dispatch.isPending ? 'Planning…' : 'Plan shipment'}
          </Button>
        </div>
      </form>
    </Panel>
  )
}
