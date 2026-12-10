import { useMemo, useState } from 'react'
import { useParams, useSearchParams } from 'react-router'
import { Award, FileText, Lock, PackageCheck, Plus, Send, ShoppingCart, X } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import { useInventory, useNetwork } from '@/lib/queries'
import { useWorkspace } from '@/app/workspace'
import { Badge, Button, EmptyState, Field, Meter, Panel, Segmented, Skeleton, cx, inputClass, selectClass, type Tone } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import {
  useAwardRfq, useCancelOrder, useCancelRfq, useCreateRfq, usePlaceOrder, usePurchaseOrders, useReceiveOrder, useRfq, useRfqs, useSuppliers,
  type PoStatus, type PurchaseOrder, type Quote, type RfqDetail, type RfqStatus,
} from './api'
import c from '@/features/directives/command.module.css'
import o from './ops.module.css'
import { Modal } from '@/components/ui/Modal'
import { RecordForm } from '@/features/masterdata/RecordForm'
import { useMasterList } from '@/features/masterdata/api'
import { num, str, type FieldDef, type Values } from '@/features/masterdata/fields'

type Tab = 'rfqs' | 'suppliers' | 'orders'

const rfqTone: Record<RfqStatus, Tone> = { Open: 'info', Awarded: 'success', Cancelled: 'neutral' }
const poTone: Record<PoStatus, Tone> = { Open: 'info', Overdue: 'warning', Received: 'success', ReceivedLate: 'warning', Cancelled: 'neutral' }
const poLabel: Record<PoStatus, string> = { Open: 'Open', Overdue: 'Overdue', Received: 'Received', ReceivedLate: 'Received late', Cancelled: 'Cancelled' }

export default function ProcurementPage() {
  const { workspaceId = '' } = useParams()
  const { ctx } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const live = !ctx.isSimulated
  // RFQs collect simulated quotes, so a live workspace works from suppliers and purchase orders only.
  const tabs: Tab[] = live ? ['orders', 'suppliers'] : ['rfqs', 'suppliers', 'orders']
  const tab = (tabs.includes(params.get('tab') as Tab) ? params.get('tab') : tabs[0]) as Tab
  const setTab = (t: Tab) => setParams(p => { p.set('tab', t); return p }, { replace: true })

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Procurement</h1>
          <p>{live
            ? "Place purchase orders at the price your supplier quoted and record each delivery when it arrives: the goods are received into stock and the supplier's on-time record updates."
            : 'Issue requests for quotation, compare suppliers on landed cost and delivery record, and award purchase orders the simulation then delivers. Suppliers, quotes and deliveries are simulated.'}</p>
        </div>
        <Segmented label="Procurement view" value={tab} onChange={setTab}
          options={tabs.map(v => ({ value: v, label: v === 'rfqs' ? 'RFQs' : v === 'suppliers' ? 'Suppliers' : 'Purchase orders' }))} />
      </header>
      {tab === 'rfqs' ? <RfqWorkspace w={workspaceId} /> : tab === 'suppliers' ? <Suppliers w={workspaceId} /> : <Orders w={workspaceId} />}
    </div>
  )
}

// ── RFQs ────────────────────────────────────────────────────────────────────────────────────────────────

function RfqWorkspace({ w }: { w: string }) {
  const { can } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const list = useRfqs(w)
  const selected = params.get('rfq') ?? list.data?.[0]?.id ?? null
  const select = (id: string) => setParams(p => { p.set('rfq', id); return p }, { replace: true })

  return (
    <div className={c.layout}>
      <div className={c.side}>
        {can(P.procurementManage) ? <NewRfq w={w} onCreated={select} />
          : <Panel title="New RFQ"><div className={c.locked}><Lock size={15} /><span>Issuing and awarding RFQs needs the procurement.manage permission (Procurement Manager).</span></div></Panel>}
        <Panel title="Requests for quotation" subtitle="Most recent 100" flush>
          {list.isPending ? <div className={c.pad}><Skeleton h={14} /><Skeleton h={14} w="70%" style={{ marginTop: 10 }} /></div>
            : list.error ? <div className={c.pad}>{errorMessage(list.error)}</div>
            : list.data.length === 0 ? <div className={cx(c.pad, c.muted)}>No RFQs in this run yet.</div>
            : (
              <ul className={c.history}>
                {list.data.map(r => (
                  <li key={r.id}>
                    <button className={cx(c.historyRow, r.id === selected && c.historyActive)} onClick={() => select(r.id)}>
                      <div className={c.historyTop}><strong>{r.number}</strong><Badge tone={rfqTone[r.status]}>{r.status}</Badge></div>
                      <div className={c.historyText}>{fmt.number(r.units)} × {r.sku} → {r.warehouseCode}</div>
                      <div className={c.historyMeta}>
                        {r.awardedSupplier ? `${r.awardedSupplier} · ${r.purchaseOrderNumber ?? ''}` : `${r.quoteCount} quotes · need by ${fmt.short(r.neededBy)}`}
                      </div>
                    </button>
                  </li>
                ))}
              </ul>
            )}
        </Panel>
      </div>
      <div className={c.main}>
        {selected ? <RfqView w={w} id={selected} />
          : <Panel><EmptyState icon={<FileText size={22} />} title="No RFQ selected">Issue an RFQ to collect simulated quotes from every supplier of the product's category.</EmptyState></Panel>}
      </div>
    </div>
  )
}

function NewRfq({ w, onCreated }: { w: string; onCreated: (id: string) => void }) {
  const { ctx } = useWorkspace()
  const network = useNetwork(w)
  const sites = network.data?.warehouses ?? []
  const [site, setSite] = useState('')
  const siteId = site || sites.find(s => s.kind === 'Hub')?.id || ''
  const inventory = useInventory(w, siteId ? { warehouseId: siteId, pageSize: '200', sort: 'cover' } : { pageSize: '1' })
  const rows = siteId ? inventory.data?.items ?? [] : []
  const [product, setProduct] = useState('')
  const row = rows.find(r => r.productId === product) ?? rows[0]
  const [units, setUnits] = useState('')
  const [days, setDays] = useState('7')
  const [note, setNote] = useState('')
  const create = useCreateRfq(w)
  const suggested = row ? Math.max(1, Math.ceil(row.averageDailyDemand * 14)) : 0
  const qty = Number(units || suggested)

  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (!row) return
    create.mutate({ productId: row.productId, warehouseId: siteId, units: qty, neededInDays: Number(days), note: note.trim() || null }, {
      onSuccess: d => { toast.success(`${d.rfq.number} issued`, `${d.quotes.length} suppliers quoted.`); setUnits(''); setNote(''); onCreated(d.rfq.id) },
      onError: err => toast.error('RFQ not issued', errorMessage(err)),
    })
  }

  return (
    <Panel title="New RFQ" subtitle="Every supplier of the category quotes at once">
      <form className={o.form} onSubmit={submit} aria-label="New RFQ">
        <Field label="Deliver to" htmlFor="rfq-site">
          <select id="rfq-site" className={selectClass} value={siteId} onChange={e => { setSite(e.target.value); setProduct('') }}>
            {sites.map(s => <option key={s.id} value={s.id}>{s.code} · {s.city}</option>)}
          </select>
        </Field>
        <Field label="Product" htmlFor="rfq-product">
          <select id="rfq-product" className={selectClass} value={row?.productId ?? ''} onChange={e => setProduct(e.target.value)} disabled={rows.length === 0}>
            {rows.map(r => <option key={r.productId} value={r.productId}>{r.sku} · {fmt.days(r.daysOfCover)} cover</option>)}
          </select>
        </Field>
        <div className={o.row2}>
          <Field label="Units" htmlFor="rfq-units">
            <input id="rfq-units" className={inputClass} type="number" min={1} max={1000000} placeholder={String(suggested)} value={units} onChange={e => setUnits(e.target.value)} />
          </Field>
          <Field label="Needed in (days)" htmlFor="rfq-days">
            <input id="rfq-days" className={inputClass} type="number" min={1} max={90} value={days} onChange={e => setDays(e.target.value)} />
          </Field>
        </div>
        <Field label="Note (optional)" htmlFor="rfq-note">
          <input id="rfq-note" className={inputClass} maxLength={500} value={note} onChange={e => setNote(e.target.value)} />
        </Field>
        <div className={o.formFoot}>
          <span>{row ? <>At standard cost ≈ {fmt.inrCompact(row.unitCost * qty)}{row.unitCost * qty > ctx.approvalLimit && <span className={o.warn}> · above your {fmt.inrCompact(ctx.approvalLimit)} award limit</span>}</> : 'Pick a site and product'}</span>
          <Button type="submit" variant="primary" icon={<Send size={14} />} disabled={!row || !(qty > 0) || create.isPending}>{create.isPending ? 'Issuing…' : 'Issue RFQ'}</Button>
        </div>
      </form>
    </Panel>
  )
}

function RfqView({ w, id }: { w: string; id: string }) {
  const q = useRfq(w, id)
  const award = useAwardRfq(w)
  const cancel = useCancelRfq(w)
  if (q.isPending) return <Panel><div className={c.pad}><Skeleton h={18} w="40%" /><Skeleton h={120} style={{ marginTop: 14 }} /></div></Panel>
  if (q.error) return <Panel><div className={c.pad}>{errorMessage(q.error)}</div></Panel>
  const d: RfqDetail = q.data
  const r = d.rfq

  const doAward = (quote: Quote) =>
    award.mutate({ id: r.id, quoteId: quote.id }, {
      onSuccess: res => toast.success(`${res.rfq.purchaseOrderNumber} placed with ${quote.supplierName}`, `Promised ${fmt.short(quote.promisedBy)}. Delivery is simulated.`),
      onError: err => toast.error('Award refused', errorMessage(err)),
    })

  return (
    <div className={c.detail}>
      <Panel
        title={<span className={c.detailTitle}>{r.number}<Badge tone={rfqTone[r.status]}>{r.status}</Badge></span>}
        subtitle={`${fmt.number(r.units)} × ${r.sku} (${r.productName}) to ${r.warehouseCode} · need by ${fmt.dateTime(r.neededBy)} · issued by ${r.createdBy}`}
        actions={d.permissions.canCancel && (
          <Button variant="ghost" icon={<X size={14} />} disabled={cancel.isPending}
            onClick={() => cancel.mutate(r.id, { onSuccess: () => toast.success(`${r.number} cancelled`), onError: err => toast.error('Not cancelled', errorMessage(err)) })}>
            Cancel RFQ
          </Button>
        )}>
        <div className={c.pad} style={{ display: 'grid', gap: 10 }}>
          <blockquote className={c.quote}>{d.recommendation}</blockquote>
          {d.note && <div className={o.hint}>Note: {d.note}</div>}
          {r.status === 'Awarded' && <div className={o.hint}>Awarded by {d.awardedBy} at {d.awardedAt && fmt.dateTime(d.awardedAt)} · {r.purchaseOrderNumber}</div>}
          {d.permissions.awardBlockedReason && r.status === 'Open' && <div className={c.locked}><Lock size={15} /><span>{d.permissions.awardBlockedReason}</span></div>}
        </div>
      </Panel>
      <Panel title="Quote comparison" subtitle={`Standard cost ${fmt.inr(d.standardUnitCost)} a unit. Risk-adjusted cost adds half the expected lateness share to the landed total.`} flush>
        <div className={o.tableWrap}>
          <table className={o.table}>
            <thead>
              <tr>
                <th>Supplier</th><th className={o.num}>Goods + freight</th><th className={o.num}>Landed total</th>
                <th className={o.num}>Promised</th><th className={o.num}>On time</th><th className={o.num}>Risk-adjusted</th><th />
              </tr>
            </thead>
            <tbody>
              {d.quotes.map(quote => {
                const over = quote.landedTotal > d.permissions.approvalLimit
                return (
                  <tr key={quote.id} className={cx(quote.recommended && o.recommended)}>
                    <td>
                      <strong>{quote.supplierName}</strong>
                      <span className={o.sub}>{quote.supplierCode} · {quote.city}{quote.recommended && ' · recommended'}</span>
                    </td>
                    <td className={o.num}>{fmt.inr(quote.unitPrice)} × {fmt.number(r.units)}<span className={o.sub}>+ {fmt.inr(quote.freight)} freight</span></td>
                    <td className={o.num}><strong>{fmt.inr(quote.landedTotal)}</strong><span className={o.sub}>{fmt.inr(quote.landedUnitCost)} / unit</span></td>
                    <td className={o.num}>
                      {fmt.short(quote.promisedBy)}
                      <span className={o.sub}>{quote.meetsNeedBy ? `${fmt.decimal(quote.leadTimeHours / 24)} d lead` : <Badge tone="warning">Misses need-by</Badge>}</span>
                    </td>
                    <td className={o.num}>{fmt.percent(quote.onTimeRate, 0)}</td>
                    <td className={o.num}>{fmt.inr(quote.riskAdjustedCost)}</td>
                    <td className={o.num}>
                      {quote.awarded ? <Badge tone="success" dot>Awarded</Badge>
                        : d.permissions.canAward && (
                          <Button size="sm" variant={quote.recommended ? 'primary' : 'secondary'} icon={<Award size={13} />} disabled={award.isPending || over}
                            title={over ? `Above your approval limit of ${fmt.inr(d.permissions.approvalLimit)}` : undefined}
                            onClick={() => doAward(quote)}>
                            {over ? 'Over limit' : 'Award'}
                          </Button>
                        )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </Panel>
    </div>
  )
}

// ── Suppliers ───────────────────────────────────────────────────────────────────────────────────────────

function Suppliers({ w }: { w: string }) {
  const q = useSuppliers(w)
  return (
    <Panel title="Supplier scorecards" subtitle="On-time rate is smoothed towards 80% while a record is short, so one delivery cannot make or break a supplier." flush>
      {q.isPending ? <div className={c.pad}><Skeleton h={120} /></div>
        : q.error ? <div className={c.pad}>{errorMessage(q.error)}</div>
        : q.data.length === 0 ? <EmptyState icon={<ShoppingCart size={22} />} title="No suppliers">This workspace has no suppliers yet.</EmptyState>
        : (
          <div className={o.tableWrap}>
            <table className={o.table}>
              <thead>
                <tr>
                  <th>Supplier</th><th>Categories</th><th className={o.num}>Lead time</th><th className={o.num}>Price index</th><th className={o.num}>To hub</th>
                  <th className={o.num}>Delivered</th><th className={o.num}>On time</th><th className={o.num}>Avg delay when late</th><th className={o.num}>Open POs</th><th className={o.num}>Spend</th>
                </tr>
              </thead>
              <tbody>
                {q.data.map(s => (
                  <tr key={s.id}>
                    <td><strong>{s.name}</strong><span className={o.sub}>{s.code} · {s.city}</span></td>
                    <td style={{ whiteSpace: 'normal', maxWidth: 260 }}>{s.categories.join(', ')}</td>
                    <td className={o.num}>{s.leadTimeDays} d</td>
                    <td className={o.num}>{s.priceIndex.toFixed(2)}</td>
                    <td className={o.num}>{fmt.km(Math.round(s.distanceToHubKm))}</td>
                    <td className={o.num}>{s.onTime}/{s.delivered}</td>
                    <td className={o.num}>
                      <div className={o.meterCell}>
                        <span>{fmt.percent(s.onTimeRate, 0)}</span>
                        <Meter value={s.onTimeRate} tone={s.onTimeRate >= 0.9 ? 'success' : s.onTimeRate >= 0.8 ? 'warning' : 'danger'} label={`${s.name} on-time rate`} />
                      </div>
                    </td>
                    <td className={o.num}>{s.averageDelayHours === null ? '—' : fmt.hours(s.averageDelayHours)}</td>
                    <td className={o.num}>{s.openOrders}</td>
                    <td className={o.num}>{fmt.inrCompact(s.spend)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
    </Panel>
  )
}

// ── Purchase orders ─────────────────────────────────────────────────────────────────────────────────────

export function PoTable({ rows, w }: { rows: PurchaseOrder[]; w?: string }) {
  const actions = !!w && rows.some(p => p.canReceive || p.canCancel)
  return (
    <div className={o.tableWrap}>
      <table className={o.table}>
        <thead>
          <tr>
            <th>PO</th><th>Supplier</th><th>Product</th><th className={o.num}>Units</th><th className={o.num}>Goods</th><th className={o.num}>Freight</th>
            <th className={o.num}>Landed / unit</th><th className={o.num}>vs standard</th><th className={o.num}>Promised</th><th>Status</th>
            {actions && <th><span className="sr-only">Actions</span></th>}
          </tr>
        </thead>
        <tbody>
          {rows.map(p => (
            <tr key={p.id}>
              <td><strong>{p.number}</strong><span className={o.sub}>{p.source}{p.rfqNumber && ` · ${p.rfqNumber}`}</span></td>
              <td>{p.supplierName ?? '—'}</td>
              <td>{p.sku}<span className={o.sub}>to {p.warehouseCode}</span></td>
              <td className={o.num}>{fmt.number(p.units)}</td>
              <td className={o.num}>{fmt.inr(p.goodsCost)}</td>
              <td className={o.num}>{fmt.inr(p.freightCost)}</td>
              <td className={o.num}>{fmt.inr(p.landedUnitCost)}</td>
              <td className={cx(o.num, p.variancePct > 0 ? c.neg : c.pos)}>{p.variancePct > 0 ? '+' : ''}{fmt.percent(p.variancePct)}</td>
              <td className={o.num}>{fmt.short(p.promisedArrival)}</td>
              <td>
                <Badge tone={poTone[p.status]}>{poLabel[p.status]}</Badge>
                {p.delayHours !== null && <span className={o.sub}>{fmt.hours(p.delayHours)} {p.status === 'Overdue' ? 'overdue' : 'late'}</span>}
                {p.receivedAt && <span className={o.sub}>{fmt.short(p.receivedAt)}</span>}
              </td>
              {actions && <td>{(p.canReceive || p.canCancel) && <PoActions w={w!} po={p} />}</td>}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** Receive (goods arrived: into stock through the ledger) or cancel an open order. Both ask for confirmation. */
function PoActions({ w, po }: { w: string; po: PurchaseOrder }) {
  const [confirm, setConfirm] = useState<'receive' | 'cancel' | null>(null)
  const receive = useReceiveOrder(w)
  const cancel = useCancelOrder(w)
  const busy = receive.isPending || cancel.isPending
  return (
    <div style={{ display: 'flex', gap: 6, justifyContent: 'flex-end' }}>
      {po.canReceive && <Button size="sm" icon={<PackageCheck size={13} />} onClick={() => setConfirm('receive')}>Receive</Button>}
      {po.canCancel && <Button size="sm" variant="ghost" icon={<X size={13} />} aria-label={`Cancel ${po.number}`} onClick={() => setConfirm('cancel')}>Cancel</Button>}
      <Modal open={confirm !== null} onOpenChange={o => { if (!o) setConfirm(null) }} width={460}
        title={confirm === 'receive' ? `Receive ${po.number}?` : `Cancel ${po.number}?`}
        description={confirm === 'receive'
          ? `${fmt.number(po.units)} × ${po.sku} go into stock at ${po.warehouseCode} now, recorded in the ledger against ${po.number}.`
          : 'The order is closed without receiving anything. This cannot be undone.'}
        footer={<>
          <Button variant="ghost" onClick={() => setConfirm(null)}>Back</Button>
          <Button variant={confirm === 'cancel' ? 'danger' : 'primary'} loading={busy} onClick={() => {
            const done = { onSuccess: () => { setConfirm(null); toast.success(confirm === 'receive' ? `${po.number} received` : `${po.number} cancelled`) } }
            if (confirm === 'receive') receive.mutate({ id: po.id }, done)
            else cancel.mutate(po.id, done)
          }}>{confirm === 'receive' ? 'Receive into stock' : 'Cancel order'}</Button>
        </>} />
    </div>
  )
}

function Orders({ w }: { w: string }) {
  const { ctx, can } = useWorkspace()
  const live = !ctx.isSimulated
  const [placing, setPlacing] = useState(false)
  const [status, setStatus] = useState<'open' | 'received' | 'cancelled' | 'all'>('open')
  const q = usePurchaseOrders(w, status)
  const late = useMemo(() => q.data?.filter(p => p.status === 'Overdue' || p.status === 'ReceivedLate').length ?? 0, [q.data])
  return (
    <Panel title="Purchase orders" subtitle={q.data ? `${q.data.length} shown · ${late} late or overdue. An open order shows the supplier's promised date.` : undefined} flush
      actions={<div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
        <Segmented label="PO status" value={status} onChange={setStatus}
          options={[{ value: 'open', label: 'Open' }, { value: 'received', label: 'Received' }, ...(live ? [{ value: 'cancelled' as const, label: 'Cancelled' }] : []), { value: 'all', label: 'All' }]} />
        {live && can(P.procurementManage) && <Button size="sm" variant="primary" icon={<Plus size={13} />} onClick={() => setPlacing(true)}>New purchase order</Button>}
      </div>}>
      {q.isPending ? <div className={c.pad}><Skeleton h={120} /></div>
        : q.error ? <div className={c.pad}>{errorMessage(q.error)}</div>
        : q.data.length === 0 ? <EmptyState icon={<ShoppingCart size={22} />} title={status === 'open' ? 'No open purchase orders' : 'No purchase orders'}>
            {live ? 'Place an order when you buy from a supplier, then record its delivery here when the goods arrive.' : 'Award an RFQ to place one.'}
          </EmptyState>
        : <PoTable rows={q.data} w={w} />}
      {placing && <PlaceOrder w={w} onClose={() => setPlacing(false)} />}
    </Panel>
  )
}

function PlaceOrder({ w, onClose }: { w: string; onClose: () => void }) {
  const { ctx } = useWorkspace()
  const network = useNetwork(w)
  const products = useMasterList(w, 'products')
  const suppliers = useMasterList(w, 'suppliers')
  const place = usePlaceOrder(w)
  const [inAWeek] = useState(() => new Date(Date.now() + 7 * 86_400_000).toISOString().slice(0, 10))
  const fields: FieldDef[] = [
    { key: 'supplierId', label: 'Supplier', type: 'select', options: (suppliers.data ?? []).map(s => ({ value: s.id, label: `${s.code} · ${s.name}` })),
      hint: 'Leave empty for a one-off purchase.' },
    { key: 'warehouseId', label: 'Deliver to', type: 'select', required: true, options: (network.data?.warehouses ?? []).map(s => ({ value: s.id, label: `${s.code} · ${s.city}` })) },
    { key: 'productId', label: 'Product', type: 'select', required: true, options: (products.data ?? []).map(p => ({ value: p.id, label: `${p.sku} · ${p.name}` })) },
    { key: 'units', label: 'Units', type: 'number', required: true, integer: true },
    { key: 'unitPrice', label: 'Unit price (₹)', type: 'number', required: true, hint: 'As quoted by the supplier.' },
    { key: 'freight', label: 'Freight (₹)', type: 'number', placeholder: '0' },
    { key: 'promisedArrival', label: 'Promised delivery', type: 'date', required: true },
  ]
  const submit = (v: Values) => {
    place.mutate({
      supplierId: str(v.supplierId) || null, warehouseId: str(v.warehouseId), productId: str(v.productId), units: num(v.units) ?? 0,
      unitPrice: num(v.unitPrice) ?? 0, freight: num(v.freight) ?? 0,
      // End of the promised day, India time.
      promisedArrival: new Date(`${str(v.promisedArrival)}T18:00:00+05:30`).toISOString(),
    }, { onSuccess: po => { toast.success(`${po.number} placed`, `${fmt.inr(po.totalCost)} · promised ${fmt.short(po.promisedArrival)}`); onClose() } })
  }
  return (
    <RecordForm open title="New purchase order" fields={fields} initial={{ promisedArrival: inAWeek }} editing={false} submitLabel="Place order"
      description={`Orders above your approval limit (${fmt.inr(ctx.approvalLimit)}) are refused.`}
      onClose={onClose} onSubmit={submit} pending={place.isPending} error={place.error} />
  )
}
