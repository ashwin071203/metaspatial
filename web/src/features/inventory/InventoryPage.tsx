import { useMemo, useState } from 'react'
import { Link, useParams, useSearchParams } from 'react-router'
import { ArrowDown, ArrowUp, ChevronLeft, ChevronRight, FileUp, History, PackageSearch, Plus } from 'lucide-react'
import { useInventory, useNetwork } from '@/lib/queries'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import type { ImportKind } from '@/lib/types'
import { useWorkspace } from '@/app/workspace'
import { Badge, Button, EmptyState, Meter, Segmented, Skeleton, cx, inputClass, selectClass, type Tone } from '@/components/ui'
import { Modal } from '@/components/ui/Modal'
import { toast } from '@/components/ui/toast'
import { useImportKinds, useMasterList } from '@/features/masterdata/api'
import { ImportDialog } from '@/features/masterdata/ImportDialog'
import { RecordForm } from '@/features/masterdata/RecordForm'
import { num, str, type FieldDef, type Values } from '@/features/masterdata/fields'
import { movementLabel, useMovements, useRecordMovement, type MovementKind, type RecordMovementRequest } from './api'
import t from '@/components/table/table.module.css'

const STATUSES = [['', 'All'], ['atrisk', 'At risk'], ['stockout', 'Stockout'], ['critical', 'Critical'], ['low', 'Low'], ['healthy', 'Healthy']] as const
const tone: Record<string, Tone> = { Healthy: 'success', Low: 'warning', Critical: 'danger', Stockout: 'danger' }
const kindTone: Record<MovementKind, Tone> = {
  Opening: 'neutral', Receipt: 'success', Sale: 'info', TransferOut: 'neutral', TransferIn: 'success', Adjustment: 'warning', Count: 'neutral',
}
type View = 'positions' | 'movements'

export default function InventoryPage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const view: View = params.get('view') === 'movements' ? 'movements' : 'positions'
  const live = !ctx.isSimulated
  const canRecord = live && can(P.inventoryRecord)
  const [recording, setRecording] = useState(false)
  const [choosing, setChoosing] = useState(false)
  const [importing, setImporting] = useState<ImportKind | null>(null)

  const setView = (v: View) => setParams(() => (v === 'movements' ? new URLSearchParams({ view: v }) : new URLSearchParams()), { replace: true })

  return (
    <div className={t.page}>
      <header className={t.header}>
        <div>
          <div className="eyebrow">Records</div>
          <h1 style={{ marginTop: 6 }}>Inventory</h1>
          <p>{live
            ? 'Stock per site, built from the receipts, sales, transfers, adjustments and counts recorded in the ledger. Demand is units sold over the last 28 days, per day.'
            : 'Stock balances per site with replenishment policy, moved by the simulation. Rows are ordered by days of cover so the most urgent positions come first.'}</p>
        </div>
        <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
          {live && <Segmented label="Inventory view" value={view} onChange={setView}
            options={[{ value: 'positions', label: 'Positions' }, { value: 'movements', label: 'Ledger' }]} />}
          {canRecord && <>
            <Button icon={<FileUp size={14} />} onClick={() => setChoosing(true)}>Import CSV</Button>
            <Button variant="primary" icon={<Plus size={14} />} onClick={() => setRecording(true)}>Record movement</Button>
          </>}
        </div>
      </header>

      {view === 'movements' && live ? <Movements w={workspaceId} /> : <Positions w={workspaceId} canRecord={canRecord} onImport={() => setChoosing(true)} />}

      {recording && <MovementForm w={workspaceId} onClose={() => setRecording(false)} />}
      {choosing && <ImportChooser w={workspaceId} onClose={() => setChoosing(false)} onChoose={k => { setChoosing(false); setImporting(k) }} />}
      {importing && <ImportDialog workspaceId={workspaceId} kind={importing} base="inventory" onClose={() => setImporting(null)} />}
    </div>
  )
}

// ── Positions ───────────────────────────────────────────────────────────────────────────────────────────

function Positions({ w, canRecord, onImport }: { w: string; canRecord: boolean; onImport: () => void }) {
  const [params, setParams] = useSearchParams()
  const q = useMemo(() => ({
    warehouseId: params.get('warehouseId') ?? '', category: params.get('category') ?? '', status: params.get('status') ?? '',
    search: params.get('search') ?? '', sort: params.get('sort') ?? '', page: params.get('page') ?? '1', pageSize: '25',
  }), [params])
  const { data, isPending, isFetching, error } = useInventory(w, q)
  const network = useNetwork(w)
  const categories = useMasterList(w, 'categories')
  const filtered = !!(q.warehouseId || q.category || q.status || q.search)

  const set = (patch: Record<string, string>) => {
    const next = new URLSearchParams(params)
    Object.entries(patch).forEach(([k, v]) => (v ? next.set(k, v) : next.delete(k)))
    if (!('page' in patch)) next.delete('page')
    setParams(next, { replace: true })
  }

  const totalPages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1
  const page = Number(q.page)

  return (
    <>
      <div className={t.filters}>
        <input className={inputClass} placeholder="Search SKU or product" defaultValue={q.search} aria-label="Search inventory"
          onKeyDown={e => { if (e.key === 'Enter') set({ search: (e.target as HTMLInputElement).value.trim() }) }}
          onBlur={e => e.target.value.trim() !== q.search && set({ search: e.target.value.trim() })} />
        <select className={selectClass} value={q.warehouseId} onChange={e => set({ warehouseId: e.target.value })} aria-label="Filter by site">
          <option value="">All sites</option>
          {network.data?.warehouses.map(s => <option key={s.id} value={s.id}>{s.city} · {s.code}</option>)}
        </select>
        <select className={selectClass} value={q.category} onChange={e => set({ category: e.target.value })} aria-label="Filter by category">
          <option value="">All categories</option>
          {categories.data?.map(c => <option key={c.id}>{c.name}</option>)}
        </select>
        <div className={t.chips} role="group" aria-label="Filter by stock status">
          {STATUSES.map(([v, label]) => (
            <button key={v} className={cx(t.chip, q.status === v && t.chipOn)} aria-pressed={q.status === v} onClick={() => set({ status: v })}>{label}</button>
          ))}
        </div>
      </div>

      {error ? <EmptyState title="Could not load inventory">{errorMessage(error)}</EmptyState> : (
        <div className={t.wrap}>
          {isFetching && !isPending && <div className={t.fetching} />}
          <table className={t.table}>
            <thead>
              <tr>
                <SortHead sort={q.sort} onSort={v => set({ sort: v })} field="sku" label="Product" />
                <th>Site</th>
                <th>Status</th>
                <SortHead sort={q.sort} onSort={v => set({ sort: v })} field="onHand" label="On hand" num />
                <th className={t.num}>Available</th>
                <th className={t.num}>Safety / ROP</th>
                <th className={t.num}>Demand / day</th>
                <SortHead sort={q.sort} onSort={v => set({ sort: v })} field="cover" label="Days of cover" num />
                <SortHead sort={q.sort} onSort={v => set({ sort: v })} field="value" label="Value" num />
              </tr>
            </thead>
            <tbody>
              {isPending ? Array.from({ length: 10 }).map((_, i) => (
                <tr key={i}><td colSpan={9}><Skeleton h={14} /></td></tr>
              )) : data!.items.map(r => (
                <tr key={r.balanceId}>
                  <td><div className={t.product}><span>{r.productName}</span><small className="mono">{r.sku} · {r.category}</small></div></td>
                  <td><span className="mono">{r.warehouseCode}</span> <span className="muted">{r.city}</span></td>
                  <td><Badge tone={tone[r.status]} dot>{r.status}</Badge></td>
                  <td className={cx(t.num, 'mono')}>{fmt.number(r.onHand)}</td>
                  <td className={cx(t.num, 'mono')}>{fmt.number(r.available)}</td>
                  <td className={cx(t.num, 'mono')}>{fmt.number(r.safetyStock)} / {fmt.number(r.reorderPoint)}</td>
                  <td className={cx(t.num, 'mono')}>{fmt.decimal(r.averageDailyDemand)}</td>
                  <td className={t.num}>
                    <div className={t.coverCell}>
                      <span className="mono">{fmt.days(r.daysOfCover)}</span>
                      <Meter value={Math.min(1, (r.daysOfCover ?? 0) / 30)} tone={r.status === 'Healthy' ? 'success' : r.status === 'Low' ? 'warning' : 'danger'} label="Days of cover" />
                    </div>
                  </td>
                  <td className={cx(t.num, 'mono')}>{fmt.inrCompact(r.value)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {data && !data.items.length && (filtered ? (
            <EmptyState icon={<PackageSearch size={20} />} title="No stock positions match these filters"
              action={<Button size="sm" onClick={() => setParams({}, { replace: true })}>Clear filters</Button>}>Try a different site, category or status.</EmptyState>
          ) : (
            <EmptyState icon={<PackageSearch size={20} />} title="No stock recorded yet"
              action={canRecord ? <Button size="sm" variant="primary" icon={<FileUp size={13} />} onClick={onImport}>Import opening stock</Button>
                : <Link to="../master-data">Set up master data</Link>}>
              A position appears when a site first holds a product: import opening stock, record a receipt, or set a stock policy in master data.
            </EmptyState>
          ))}
        </div>
      )}

      {data && data.total > 0 && (
        <div className={t.pager}>
          <span>{fmt.number((page - 1) * data.pageSize + 1)}–{fmt.number(Math.min(page * data.pageSize, data.total))} of {fmt.number(data.total)} positions</span>
          <div className={t.pagerBtns}>
            <Button size="sm" iconOnly icon={<ChevronLeft size={14} />} disabled={page <= 1} onClick={() => set({ page: String(page - 1) })} aria-label="Previous page" />
            <Button size="sm" iconOnly icon={<ChevronRight size={14} />} disabled={page >= totalPages} onClick={() => set({ page: String(page + 1) })} aria-label="Next page" />
          </div>
        </div>
      )}
    </>
  )
}

// ── Ledger ──────────────────────────────────────────────────────────────────────────────────────────────

function Movements({ w }: { w: string }) {
  const [params, setParams] = useSearchParams()
  const q = { warehouseId: params.get('warehouseId') ?? '', kind: params.get('kind') ?? '', page: params.get('page') ?? '1', pageSize: '50' }
  const { data, isPending, isFetching, error } = useMovements(w, q)
  const network = useNetwork(w)
  const set = (patch: Record<string, string>) => {
    const next = new URLSearchParams(params)
    Object.entries(patch).forEach(([k, v]) => (v ? next.set(k, v) : next.delete(k)))
    if (!('page' in patch)) next.delete('page')
    setParams(next, { replace: true })
  }
  const totalPages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1
  const page = Number(q.page)

  return (
    <>
      <div className={t.filters}>
        <select className={selectClass} value={q.warehouseId} onChange={e => set({ warehouseId: e.target.value })} aria-label="Filter ledger by site">
          <option value="">All sites</option>
          {network.data?.warehouses.map(s => <option key={s.id} value={s.id}>{s.city} · {s.code}</option>)}
        </select>
        <select className={selectClass} value={q.kind} onChange={e => set({ kind: e.target.value })} aria-label="Filter ledger by kind">
          <option value="">All movements</option>
          {(Object.keys(movementLabel) as MovementKind[]).map(k => <option key={k} value={k}>{movementLabel[k]}</option>)}
        </select>
      </div>
      {error ? <EmptyState title="Could not load the ledger">{errorMessage(error)}</EmptyState> : (
        <div className={t.wrap}>
          {isFetching && !isPending && <div className={t.fetching} />}
          <table className={t.table} aria-label="Stock ledger">
            <thead>
              <tr>
                <th>When</th><th>Product</th><th>Site</th><th>Movement</th><th className={t.num}>Quantity</th><th className={t.num}>Change</th>
                <th className={t.num}>On hand after</th><th>Reference</th><th>Recorded by</th>
              </tr>
            </thead>
            <tbody>
              {isPending ? Array.from({ length: 8 }).map((_, i) => <tr key={i}><td colSpan={9}><Skeleton h={14} /></td></tr>)
                : data!.items.map(m => (
                  <tr key={m.id}>
                    <td className="mono">{fmt.short(m.occurredAt)}</td>
                    <td><div className={t.product}><span>{m.productName}</span><small className="mono">{m.sku}</small></div></td>
                    <td className="mono">{m.warehouseCode}</td>
                    <td>
                      <Badge tone={kindTone[m.kind]}>{movementLabel[m.kind]}</Badge>
                      {m.sourceType === 'SalesHistory' && <small className="muted" style={{ display: 'block' }}>History · demand only</small>}
                    </td>
                    <td className={cx(t.num, 'mono')}>{fmt.number(m.quantity)}</td>
                    <td className={cx(t.num, 'mono')} style={{ color: m.delta > 0 ? 'var(--success)' : m.delta < 0 ? 'var(--danger)' : undefined }}>
                      {m.delta > 0 ? '+' : ''}{fmt.number(m.delta)}
                    </td>
                    <td className={cx(t.num, 'mono')}>{fmt.number(m.balanceAfter)}</td>
                    <td>
                      {m.reference ?? '—'}
                      {m.note && <small className="muted" style={{ display: 'block' }}>{m.note}</small>}
                    </td>
                    <td>{m.recordedBy}<small className="muted" style={{ display: 'block' }}>{fmt.short(m.recordedAt)}</small></td>
                  </tr>
                ))}
            </tbody>
          </table>
          {data && !data.items.length && (
            <EmptyState icon={<History size={20} />} title="No movements recorded">Receipts, sales, transfers, adjustments and counts appear here as they are recorded.</EmptyState>
          )}
        </div>
      )}
      {data && data.total > 0 && (
        <div className={t.pager}>
          <span>{fmt.number((page - 1) * data.pageSize + 1)}–{fmt.number(Math.min(page * data.pageSize, data.total))} of {fmt.number(data.total)} movements</span>
          <div className={t.pagerBtns}>
            <Button size="sm" iconOnly icon={<ChevronLeft size={14} />} disabled={page <= 1} onClick={() => set({ page: String(page - 1) })} aria-label="Previous page" />
            <Button size="sm" iconOnly icon={<ChevronRight size={14} />} disabled={page >= totalPages} onClick={() => set({ page: String(page + 1) })} aria-label="Next page" />
          </div>
        </div>
      )}
    </>
  )
}

// ── Recording ───────────────────────────────────────────────────────────────────────────────────────────

const KIND_HELP: Record<RecordMovementRequest['kind'], string> = {
  Receipt: 'Units received into stock.',
  Sale: 'Units sold or issued to customers; counts toward demand.',
  Adjustment: 'The change: negative to remove units (damage, loss), positive to add found stock. A reason is required.',
  Count: 'The quantity physically counted; on hand is set to it.',
}

function MovementForm({ w, onClose }: { w: string; onClose: () => void }) {
  const network = useNetwork(w)
  const products = useMasterList(w, 'products')
  const record = useRecordMovement(w)
  const [kind, setKind] = useState<RecordMovementRequest['kind']>('Receipt')
  const fields: FieldDef[] = [
    { key: 'kind', label: 'Movement', type: 'select', required: true, hint: KIND_HELP[kind],
      options: (Object.keys(KIND_HELP) as RecordMovementRequest['kind'][]).map(k => ({ value: k, label: k })) },
    { key: 'warehouseId', label: 'Site', type: 'select', required: true,
      options: (network.data?.warehouses ?? []).map(s => ({ value: s.id, label: `${s.code} · ${s.city}` })) },
    { key: 'productId', label: 'Product', type: 'select', required: true,
      options: (products.data ?? []).map(p => ({ value: p.id, label: `${p.sku} · ${p.name}` })) },
    { key: 'quantity', label: kind === 'Adjustment' ? 'Change (units)' : kind === 'Count' ? 'Counted quantity' : 'Quantity', type: 'number', required: true, integer: true },
    { key: 'occurredAt', label: 'When', type: 'datetime', hint: 'Leave empty for now.' },
    { key: 'reference', label: 'Reference', type: 'text', max: 64, placeholder: kind === 'Sale' ? 'Invoice number' : 'GRN or document number' },
    { key: 'note', label: 'Note', type: 'text', max: 300, required: kind === 'Adjustment', placeholder: kind === 'Adjustment' ? 'Reason, e.g. damaged in handling' : undefined },
  ]
  const submit = (v: Values) => {
    const when = str(v.occurredAt)
    record.mutate({
      kind: str(v.kind) as RecordMovementRequest['kind'], warehouseId: str(v.warehouseId), productId: str(v.productId), quantity: num(v.quantity) ?? 0,
      occurredAt: when ? new Date(when).toISOString() : null, reference: str(v.reference) || null, note: str(v.note) || null,
    }, {
      onSuccess: r => {
        toast.success(`${movementLabel[r.movement.kind]} recorded`, `${r.movement.sku} at ${r.movement.warehouseCode}: ${fmt.number(r.position.onHand)} on hand.`)
        onClose()
      },
    })
  }
  return (
    <FormWithKind kind={kind} onKind={setKind} fields={fields} onClose={onClose} onSubmit={submit} pending={record.isPending} error={record.error} />
  )
}

/** The record form, re-labelled as the movement kind changes (the kind select drives which help and labels show). */
function FormWithKind({ kind, onKind, fields, onClose, onSubmit, pending, error }: {
  kind: string; onKind: (k: RecordMovementRequest['kind']) => void; fields: FieldDef[]; onClose: () => void; onSubmit: (v: Values) => void
  pending: boolean; error: unknown
}) {
  return (
    <div onChange={e => { const el = e.target as unknown as HTMLSelectElement; if (el.id === 'f-kind') onKind(el.value as RecordMovementRequest['kind']) }}>
      <RecordForm open title="Record a stock movement" description="It is added to the ledger with your name and changes on-hand immediately."
        fields={fields} initial={{ kind }} editing={false} submitLabel="Record" onClose={onClose} onSubmit={onSubmit} pending={pending} error={error} />
    </div>
  )
}

function ImportChooser({ w, onClose, onChoose }: { w: string; onClose: () => void; onChoose: (k: ImportKind) => void }) {
  const kinds = useImportKinds(w, 'inventory')
  return (
    <Modal open onOpenChange={o => { if (!o) onClose() }} title="Import operations from CSV" width={520}
      description="Every row is checked before anything is saved; a file with any problem saves nothing.">
      <div style={{ display: 'grid', gap: 8 }}>
        {kinds.isPending ? <Skeleton h={120} /> : kinds.error ? <span>{errorMessage(kinds.error)}</span> : kinds.data.map(k => (
          <button key={k.kind} className={t.chip} style={{ textAlign: 'left', padding: '10px 12px', height: 'auto', display: 'block' }} onClick={() => onChoose(k)}>
            <strong>{k.label}</strong>
            <small className="muted" style={{ display: 'block', marginTop: 2, whiteSpace: 'normal' }}>{k.description}</small>
          </button>
        ))}
      </div>
    </Modal>
  )
}

/** Sortable column header: asc → desc → unsorted. */
function SortHead({ field, label, num: isNum, sort, onSort }: { field: string; label: string; num?: boolean; sort: string; onSort: (v: string) => void }) {
  const active = sort.replace('-', '') === field
  const desc = sort.startsWith('-')
  return (
    <th className={isNum ? t.num : undefined} aria-sort={active ? (desc ? 'descending' : 'ascending') : 'none'}>
      <button className={cx(t.sortBtn, active && t.sortActive)} onClick={() => onSort(active && !desc ? `-${field}` : active ? '' : field)}>
        {label}{active && (desc ? <ArrowDown size={12} /> : <ArrowUp size={12} />)}
      </button>
    </th>
  )
}
