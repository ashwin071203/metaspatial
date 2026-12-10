import { useMemo, useState, type ReactNode } from 'react'
import { useParams } from 'react-router'
import { motion } from 'motion/react'
import { Check, Database, FileUp, Layers, Pencil, Plus, Trash2 } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import type { CategoryRecord, ImportKind, LaneRecord, ProductRecord, SiteRecord, StockPolicyRecord, SupplierRecord, VehicleRecord, ZoneRecord } from '@/lib/types'
import { Badge, Button, EmptyState, Skeleton, Tip, cx, inputClass } from '@/components/ui'
import { Modal } from '@/components/ui/Modal'
import { toast } from '@/components/ui/toast'
import t from '@/components/table/table.module.css'
import { useDeleteRecord, useImportKinds, useMasterList, useMasterSummary, useSaveRecord, useSetPolicy, useStockPolicies, type MasterKind } from './api'
import { ImportDialog } from './ImportDialog'
import { RecordForm } from './RecordForm'
import { num, str, type FieldDef, type Values } from './fields'
import s from './masterdata.module.css'

type Tab = MasterKind | 'stock-policies'

const STEPS: { tab: Tab; label: string; count: (x: Counts) => number; why: string }[] = [
  { tab: 'categories', label: 'Categories', count: x => x.categories, why: 'Group products; suppliers and zones refer to them.' },
  { tab: 'sites', label: 'Sites', count: x => x.sites, why: 'Warehouses and distribution centres, placed on the twin.' },
  { tab: 'lanes', label: 'Lanes', count: x => x.lanes, why: 'Road links between sites, for transfers.' },
  { tab: 'vehicles', label: 'Fleet', count: x => x.vehicles, why: 'Trucks that carry transfers.' },
  { tab: 'products', label: 'Products', count: x => x.products, why: 'The SKUs you stock, with cost, price and volume.' },
  { tab: 'suppliers', label: 'Suppliers', count: x => x.suppliers, why: 'Who you buy from, by category.' },
  { tab: 'stock-policies', label: 'Stock policies', count: x => x.stockPolicies, why: 'Which products each site stocks, and when to reorder.' },
]
interface Counts { categories: number; sites: number; lanes: number; vehicles: number; products: number; suppliers: number; stockPolicies: number }

const SITE_KINDS = [{ value: 'Hub', label: 'Hub (central)' }, { value: 'Regional', label: 'Regional distribution centre' }]
const ZONE_KINDS = ['Storage', 'Inbound', 'Outbound', 'Staging'].map(v => ({ value: v, label: v }))
const VEHICLE_TYPES = [
  { value: 'Lcv14Ft', label: 'LCV 14 ft' }, { value: 'Truck20Ft', label: 'Truck 20 ft' }, { value: 'Truck32Ft', label: 'Truck 32 ft' }, { value: 'Other', label: 'Other' },
]

export default function MasterDataPage() {
  const { workspaceId = '' } = useParams()
  const summary = useMasterSummary(workspaceId)
  const [tab, setTab] = useState<Tab>('categories')
  const counts = summary.data

  return (
    <div className={t.page}>
      <header className={t.header}>
        <div>
          <div className="eyebrow">Setup</div>
          <h1 style={{ marginTop: 6 }}>Master data</h1>
          <p>What your network is made of. Add records one at a time or import them from CSV; every other view (twin, inventory, logistics) is built from these.</p>
        </div>
        {counts && !counts.canManage && <Badge tone="neutral">Read only — your role cannot change master data</Badge>}
      </header>

      <ol className={s.steps} aria-label="Setup checklist">
        {STEPS.map((step, i) => {
          const n = counts ? step.count(counts) : null
          return (
            <li key={step.tab}>
              <button className={cx(s.step, tab === step.tab && s.stepOn)} onClick={() => setTab(step.tab)} aria-current={tab === step.tab ? 'step' : undefined}>
                <span className={cx(s.stepDot, n ? s.stepDone : undefined)}>{n ? <Check size={12} /> : i + 1}</span>
                <span className={s.stepText}>
                  <strong>{step.label}</strong>
                  <small>{n == null ? '…' : n === 0 ? step.why : `${fmt.number(n)} recorded`}</small>
                </span>
              </button>
            </li>
          )
        })}
      </ol>

      <div className={s.tabs} role="tablist">
        {STEPS.map(step => (
          <button key={step.tab} role="tab" aria-selected={tab === step.tab} className={cx(s.tab, tab === step.tab && s.tabOn)} onClick={() => setTab(step.tab)}>
            {step.label}
            {tab === step.tab && <motion.span layoutId="md-tab" className={s.tabLine} />}
          </button>
        ))}
      </div>

      {tab === 'stock-policies'
        ? <PoliciesTab workspaceId={workspaceId} canManage={!!counts?.canManage} />
        : <RecordsTab key={tab} workspaceId={workspaceId} kind={tab} canManage={!!counts?.canManage} />}
    </div>
  )
}

// ── Record definitions ──────────────────────────────────────────────────────────────────────────────────

interface Column<T> { label: string; cell: (r: T) => ReactNode; num?: boolean }
interface Lookups { sites: SiteRecord[]; categories: CategoryRecord[] }
interface Def<T extends { id: string }> {
  singular: string
  columns: Column<T>[]
  fields: (l: Lookups) => FieldDef[]
  initial: (r?: T) => Values
  body: (v: Values) => unknown
  name: (r: T) => string
  search: (r: T) => string
  needs?: string
}

const siteOptions = (l: Lookups) => l.sites.map(x => ({ value: x.id, label: `${x.code} · ${x.name}` }))
const s0 = (v: number | null | undefined) => (v == null ? '' : String(v))

const DEFS: { [K in MasterKind]: Def<RecordOf<K>> } = {
  categories: {
    singular: 'category',
    columns: [
      { label: 'Category', cell: r => <strong>{r.name}</strong> },
      { label: 'Description', cell: r => r.description ?? <span className={s.muted}>—</span> },
      { label: 'Products', cell: r => fmt.number(r.products), num: true },
      { label: 'Suppliers', cell: r => fmt.number(r.suppliers), num: true },
    ],
    fields: () => [
      { key: 'name', label: 'Name', type: 'text', required: true, max: 32, placeholder: 'e.g. Televisions' },
      { key: 'description', label: 'Description', type: 'text', max: 200 },
    ],
    initial: r => ({ name: r?.name ?? '', description: r?.description ?? '' }),
    body: v => ({ name: str(v.name), description: str(v.description) || null }),
    name: r => r.name,
    search: r => `${r.name} ${r.description ?? ''}`,
  },
  sites: {
    singular: 'site',
    columns: [
      { label: 'Site', cell: r => <div className={t.product}><strong>{r.code}</strong><small>{r.name}</small></div> },
      { label: 'City', cell: r => r.city },
      { label: 'Type', cell: r => <Badge tone={r.kind === 'Hub' ? 'info' : 'neutral'}>{r.kind}</Badge> },
      { label: 'Capacity', cell: r => `${fmt.number(r.capacityM3)} m³`, num: true },
      { label: 'Docks', cell: r => r.dockCount, num: true },
      { label: 'Zones', cell: r => r.zones.length, num: true },
      { label: 'Location', cell: r => <span className={s.muted}>{r.latitude.toFixed(3)}, {r.longitude.toFixed(3)}</span> },
    ],
    fields: () => [
      { key: 'code', label: 'Site code', type: 'text', required: true, lockedOnEdit: true, max: 16, placeholder: 'e.g. CBE-DC', hint: 'Fixed once created; used in imports and on the twin.' },
      { key: 'name', label: 'Name', type: 'text', required: true, max: 160 },
      { key: 'city', label: 'City', type: 'text', required: true, max: 80 },
      { key: 'kind', label: 'Type', type: 'select', required: true, options: SITE_KINDS },
      { key: 'latitude', label: 'Latitude', type: 'number', required: true, placeholder: '11.0168', hint: 'Decimal degrees; places the site on the twin.' },
      { key: 'longitude', label: 'Longitude', type: 'number', required: true, placeholder: '76.9558' },
      { key: 'capacityM3', label: 'Storage capacity (m³)', type: 'number', required: true },
      { key: 'dockCount', label: 'Loading docks', type: 'number', required: true, integer: true },
    ],
    initial: r => ({ code: r?.code ?? '', name: r?.name ?? '', city: r?.city ?? '', kind: r?.kind ?? 'Regional', latitude: s0(r?.latitude),
      longitude: s0(r?.longitude), capacityM3: s0(r?.capacityM3), dockCount: s0(r?.dockCount ?? 1) }),
    body: v => ({ code: str(v.code), name: str(v.name), city: str(v.city), kind: str(v.kind), latitude: num(v.latitude), longitude: num(v.longitude),
      capacityM3: num(v.capacityM3), dockCount: num(v.dockCount) }),
    name: r => r.code,
    search: r => `${r.code} ${r.name} ${r.city}`,
  },
  lanes: {
    singular: 'lane',
    needs: 'Add at least two sites first.',
    columns: [
      { label: 'Between', cell: r => <strong>{r.originCode} ⇄ {r.destinationCode}</strong> },
      { label: 'Route', cell: r => r.corridor },
      { label: 'Distance', cell: r => fmt.km(r.distanceKm), num: true },
      { label: 'Transit', cell: r => fmt.hours(r.transitHours), num: true },
      { label: 'Toll / trip', cell: r => fmt.inr(r.tollPerTrip), num: true },
    ],
    fields: l => [
      { key: 'originWarehouseId', label: 'From site', type: 'select', required: true, options: siteOptions(l), lockedOnEdit: true },
      { key: 'destinationWarehouseId', label: 'To site', type: 'select', required: true, options: siteOptions(l), lockedOnEdit: true, hint: 'A lane runs both ways.' },
      { key: 'corridor', label: 'Route name', type: 'text', required: true, max: 80, placeholder: 'e.g. NH-544 via Salem' },
      { key: 'distanceKm', label: 'Distance (km)', type: 'number', required: true },
      { key: 'transitHours', label: 'Driving time (hours)', type: 'number', required: true },
      { key: 'tollPerTrip', label: 'Tolls per trip (₹)', type: 'number', required: true },
    ],
    initial: r => ({ originWarehouseId: r?.originWarehouseId ?? '', destinationWarehouseId: r?.destinationWarehouseId ?? '', corridor: r?.corridor ?? '',
      distanceKm: s0(r?.distanceKm), transitHours: s0(r?.transitHours), tollPerTrip: s0(r?.tollPerTrip ?? 0) }),
    body: v => ({ originWarehouseId: str(v.originWarehouseId), destinationWarehouseId: str(v.destinationWarehouseId), corridor: str(v.corridor),
      distanceKm: num(v.distanceKm), transitHours: num(v.transitHours), tollPerTrip: num(v.tollPerTrip) ?? 0 }),
    name: r => `${r.originCode} ⇄ ${r.destinationCode}`,
    search: r => `${r.originCode} ${r.destinationCode} ${r.corridor}`,
  },
  vehicles: {
    singular: 'vehicle',
    needs: 'Add a site first: every vehicle is based at one.',
    columns: [
      { label: 'Registration', cell: r => <strong className="mono">{r.registration}</strong> },
      { label: 'Type', cell: r => VEHICLE_TYPES.find(x => x.value === r.type)?.label ?? r.type },
      { label: 'Volume', cell: r => `${fmt.decimal(r.capacityM3)} m³`, num: true },
      { label: 'Payload', cell: r => `${fmt.number(r.capacityKg)} kg`, num: true },
      { label: 'Cost / km', cell: r => fmt.inr(r.costPerKm), num: true },
      { label: 'Home', cell: r => r.homeCode },
      { label: 'Status', cell: r => <Badge tone={r.status === 'Available' ? 'success' : 'info'}>{r.status}</Badge> },
    ],
    fields: l => [
      { key: 'registration', label: 'Registration', type: 'text', required: true, lockedOnEdit: true, max: 20, placeholder: 'TN 38 AB 1234' },
      { key: 'type', label: 'Type', type: 'select', required: true, options: VEHICLE_TYPES },
      { key: 'capacityM3', label: 'Load volume (m³)', type: 'number', required: true },
      { key: 'capacityKg', label: 'Payload (kg)', type: 'number', required: true },
      { key: 'costPerKm', label: 'Running cost per km (₹)', type: 'number', required: true },
      { key: 'homeWarehouseId', label: 'Home site', type: 'select', required: true, options: siteOptions(l) },
    ],
    initial: r => ({ registration: r?.registration ?? '', type: r?.type ?? 'Truck20Ft', capacityM3: s0(r?.capacityM3), capacityKg: s0(r?.capacityKg),
      costPerKm: s0(r?.costPerKm), homeWarehouseId: r?.homeWarehouseId ?? '' }),
    body: v => ({ registration: str(v.registration), type: str(v.type), capacityM3: num(v.capacityM3), capacityKg: num(v.capacityKg), costPerKm: num(v.costPerKm),
      homeWarehouseId: str(v.homeWarehouseId) }),
    name: r => r.registration,
    search: r => `${r.registration} ${r.homeCode} ${r.type}`,
  },
  products: {
    singular: 'product',
    needs: 'Add a category first: every product belongs to one.',
    columns: [
      { label: 'Product', cell: r => <div className={t.product}><strong className="mono">{r.sku}</strong><small>{r.name}</small></div> },
      { label: 'Category', cell: r => r.category },
      { label: 'Unit cost', cell: r => fmt.inr(r.unitCost), num: true },
      { label: 'Price', cell: r => fmt.inr(r.unitPrice), num: true },
      { label: 'Volume', cell: r => `${r.unitVolumeM3} m³`, num: true },
      { label: 'Weight', cell: r => `${fmt.decimal(r.unitWeightKg)} kg`, num: true },
    ],
    fields: l => [
      { key: 'sku', label: 'SKU', type: 'text', required: true, lockedOnEdit: true, max: 32, placeholder: 'e.g. TV-55-OLED' },
      { key: 'name', label: 'Name', type: 'text', required: true, max: 200 },
      { key: 'category', label: 'Category', type: 'select', required: true, options: l.categories.map(c => ({ value: c.name, label: c.name })) },
      { key: 'unitCost', label: 'Standard unit cost (₹)', type: 'number', required: true },
      { key: 'unitPrice', label: 'Selling price (₹)', type: 'number', required: true },
      { key: 'unitVolumeM3', label: 'Packed volume per unit (m³)', type: 'number', required: true, hint: 'Used for warehouse fill and truck loads.' },
      { key: 'unitWeightKg', label: 'Packed weight per unit (kg)', type: 'number', required: true },
    ],
    initial: r => ({ sku: r?.sku ?? '', name: r?.name ?? '', category: r?.category ?? '', unitCost: s0(r?.unitCost), unitPrice: s0(r?.unitPrice),
      unitVolumeM3: s0(r?.unitVolumeM3), unitWeightKg: s0(r?.unitWeightKg ?? 0) }),
    body: v => ({ sku: str(v.sku), name: str(v.name), category: str(v.category), unitCost: num(v.unitCost), unitPrice: num(v.unitPrice),
      unitVolumeM3: num(v.unitVolumeM3), unitWeightKg: num(v.unitWeightKg) ?? 0 }),
    name: r => r.sku,
    search: r => `${r.sku} ${r.name} ${r.category}`,
  },
  suppliers: {
    singular: 'supplier',
    needs: 'Add a category first: suppliers are matched to products by category.',
    columns: [
      { label: 'Supplier', cell: r => <div className={t.product}><strong>{r.code}</strong><small>{r.name}</small></div> },
      { label: 'City', cell: r => r.city },
      { label: 'Supplies', cell: r => <span className={s.wrapCell}>{r.categories.join(', ')}</span> },
      { label: 'Lead time', cell: r => `${r.leadTimeDays} d`, num: true },
    ],
    fields: l => [
      { key: 'code', label: 'Supplier code', type: 'text', required: true, lockedOnEdit: true, max: 16 },
      { key: 'name', label: 'Name', type: 'text', required: true, max: 120 },
      { key: 'city', label: 'Ships from (city)', type: 'text', required: true, max: 80 },
      { key: 'leadTimeDays', label: 'Lead time (days)', type: 'number', required: true, integer: true, hint: 'Usual days from order to dispatch (1–60).' },
      { key: 'latitude', label: 'Latitude', type: 'number' },
      { key: 'longitude', label: 'Longitude', type: 'number' },
      { key: 'categories', label: 'Categories supplied', type: 'multi', required: true, options: l.categories.map(c => c.name) },
    ],
    initial: r => ({ code: r?.code ?? '', name: r?.name ?? '', city: r?.city ?? '', leadTimeDays: s0(r?.leadTimeDays), latitude: s0(r?.latitude),
      longitude: s0(r?.longitude), categories: r?.categories ?? [] }),
    body: v => ({ code: str(v.code), name: str(v.name), city: str(v.city), leadTimeDays: num(v.leadTimeDays), latitude: num(v.latitude), longitude: num(v.longitude),
      categories: Array.isArray(v.categories) ? v.categories : [] }),
    name: r => r.code,
    search: r => `${r.code} ${r.name} ${r.city} ${r.categories.join(' ')}`,
  },
}
type RecordOf<K extends MasterKind> = K extends 'categories' ? CategoryRecord : K extends 'sites' ? SiteRecord : K extends 'lanes' ? LaneRecord
  : K extends 'vehicles' ? VehicleRecord : K extends 'products' ? ProductRecord : SupplierRecord

// ── Generic records tab ─────────────────────────────────────────────────────────────────────────────────

function RecordsTab<K extends MasterKind>({ workspaceId, kind, canManage }: { workspaceId: string; kind: K; canManage: boolean }) {
  const def = DEFS[kind] as unknown as Def<RecordOf<K>>
  const list = useMasterList(workspaceId, kind)
  const sites = useMasterList(workspaceId, 'sites', kind === 'lanes' || kind === 'vehicles')
  const categories = useMasterList(workspaceId, 'categories', kind === 'products' || kind === 'suppliers')
  const imports = useImportKinds(workspaceId)
  const save = useSaveRecord(workspaceId, kind)
  const del = useDeleteRecord(workspaceId, kind)
  const [q, setQ] = useState('')
  const [form, setForm] = useState<{ record?: RecordOf<K> } | null>(null)
  const [deleting, setDeleting] = useState<RecordOf<K> | null>(null)
  const [importing, setImporting] = useState<ImportKind | null>(null)
  const [zonesOf, setZonesOf] = useState<string | null>(null)

  const lookups: Lookups = { sites: (sites.data ?? []) as SiteRecord[], categories: (categories.data ?? []) as CategoryRecord[] }
  const rows = useMemo(() => {
    const all = (list.data ?? []) as RecordOf<K>[]
    const needle = q.trim().toLowerCase()
    return needle ? all.filter(r => def.search(r).toLowerCase().includes(needle)) : all
  }, [list.data, q, def])
  const blocked = (kind === 'lanes' && lookups.sites.length < 2) || (kind === 'vehicles' && lookups.sites.length === 0)
    || ((kind === 'products' || kind === 'suppliers') && lookups.categories.length === 0)
  const lookupsLoading = (kind === 'lanes' || kind === 'vehicles') ? sites.isLoading : (kind === 'products' || kind === 'suppliers') ? categories.isLoading : false
  const importKind = imports.data?.find(k => k.kind === kind)
  const cols = def.columns.length + (canManage ? 1 : 0)

  const submit = (v: Values) => save.mutate({ id: form?.record?.id, body: def.body(v) }, {
    onSuccess: () => { toast.success(form?.record ? `Saved ${def.singular}` : `Added ${def.singular}`); setForm(null) },
  })

  if (list.error) return <EmptyState title={`Could not load ${kind}`}>{errorMessage(list.error)}</EmptyState>
  return (
    <>
      <div className={s.toolbar}>
        <input className={inputClass} placeholder={`Search ${kind}…`} aria-label={`Search ${kind}`} value={q} onChange={e => setQ(e.target.value)} />
        {canManage && (
          <div className={s.actions}>
            {importKind && <Button icon={<FileUp size={14} />} onClick={() => setImporting(importKind)}>Import CSV</Button>}
            <Tip content={blocked ? def.needs : `Add a ${def.singular}`}>
              <span><Button variant="primary" icon={<Plus size={14} />} disabled={blocked || lookupsLoading} onClick={() => { save.reset(); setForm({}) }}>Add {def.singular}</Button></span>
            </Tip>
          </div>
        )}
      </div>
      {blocked && canManage && !lookupsLoading && <p className={s.notice}>{def.needs}</p>}

      <div className={t.wrap}>
        <table className={t.table}>
          <thead>
            <tr>
              {def.columns.map(c => <th key={c.label} className={c.num ? t.num : undefined}>{c.label}</th>)}
              {canManage && <th className={t.num}>Actions</th>}
            </tr>
          </thead>
          <tbody>
            {list.isLoading && Array.from({ length: 4 }, (_, i) => <tr key={i}><td colSpan={cols}><Skeleton h={14} /></td></tr>)}
            {!list.isLoading && rows.length === 0 && (
              <tr><td colSpan={cols}>
                <EmptyState icon={<Database size={18} />} title={q ? 'Nothing matches' : `No ${kind} yet`}>
                  {q ? 'Try another search.' : canManage ? `Add a ${def.singular} or import a CSV file.` : 'Someone with master-data rights can add them.'}
                </EmptyState>
              </td></tr>
            )}
            {rows.map(r => (
              <tr key={r.id}>
                {def.columns.map(c => <td key={c.label} className={c.num ? t.num : undefined}>{c.cell(r)}</td>)}
                {canManage && (
                  <td className={t.num}>
                    <div className={s.rowActions}>
                      {kind === 'sites' && <Button size="sm" variant="ghost" icon={<Layers size={13} />} onClick={() => setZonesOf(r.id)}>Zones</Button>}
                      <Button size="sm" variant="ghost" icon={<Pencil size={13} />} aria-label={`Edit ${def.name(r)}`} onClick={() => { save.reset(); setForm({ record: r }) }}>Edit</Button>
                      <Button size="sm" variant="ghost" icon={<Trash2 size={13} />} aria-label={`Delete ${def.name(r)}`} onClick={() => { del.reset(); setDeleting(r) }} />
                    </div>
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {form && (
        <RecordForm open title={form.record ? `Edit ${def.singular} ${def.name(form.record)}` : `Add ${def.singular}`}
          fields={def.fields(lookups)} initial={def.initial(form.record)} editing={!!form.record}
          submitLabel={form.record ? 'Save' : `Add ${def.singular}`} onClose={() => setForm(null)} onSubmit={submit} pending={save.isPending} error={save.error} />
      )}
      {deleting && (
        <Modal open onOpenChange={o => { if (!o) setDeleting(null) }} title={`Delete ${def.singular} ${def.name(deleting)}?`}
          description="Records that other records or history refer to cannot be deleted; you will be told what refers to it."
          footer={<>
            <Button onClick={() => setDeleting(null)}>Cancel</Button>
            <Button variant="danger" loading={del.isPending} onClick={() => del.mutate({ id: deleting.id }, {
              onSuccess: () => { toast.success(`Deleted ${def.name(deleting)}`); setDeleting(null) },
            })}>Delete</Button>
          </>}>
          {del.error ? <p className={s.problemBox} role="alert">{errorMessage(del.error)}</p> : null}
        </Modal>
      )}
      {importing && <ImportDialog workspaceId={workspaceId} kind={importing} onClose={() => setImporting(null)} />}
      {zonesOf && <ZonesDialog workspaceId={workspaceId} siteId={zonesOf} onClose={() => setZonesOf(null)} />}
    </>
  )
}

// ── Zones of a site ─────────────────────────────────────────────────────────────────────────────────────

function ZonesDialog({ workspaceId, siteId, onClose }: { workspaceId: string; siteId: string; onClose: () => void }) {
  const sites = useMasterList(workspaceId, 'sites')
  const categories = useMasterList(workspaceId, 'categories')
  const imports = useImportKinds(workspaceId)
  const save = useSaveRecord(workspaceId, 'zones')
  const del = useDeleteRecord(workspaceId, 'zones')
  const [form, setForm] = useState<{ zone?: ZoneRecord } | null>(null)
  const [importing, setImporting] = useState(false)
  const site = sites.data?.find(x => x.id === siteId)
  const fields: FieldDef[] = [
    { key: 'code', label: 'Zone code', type: 'text', required: true, lockedOnEdit: true, max: 16, placeholder: 'S01' },
    { key: 'name', label: 'Name', type: 'text', required: true, max: 120 },
    { key: 'kind', label: 'Type', type: 'select', required: true, options: ZONE_KINDS },
    { key: 'capacityM3', label: 'Capacity (m³)', type: 'number', required: true },
    { key: 'category', label: 'Dedicated to category', type: 'select', options: (categories.data ?? []).map(c => ({ value: c.name, label: c.name })) },
  ]
  if (!site) return null
  return (
    <>
      <Modal open={!form && !importing} onOpenChange={o => { if (!o) onClose() }} title={`Zones of ${site.code}`} width={640}
        description="Storage zones divide a site's capacity; a zone can be dedicated to a category. The warehouse view draws them."
        footer={<>
          {imports.data?.find(k => k.kind === 'zones') && <Button icon={<FileUp size={14} />} onClick={() => setImporting(true)}>Import CSV</Button>}
          <Button variant="primary" icon={<Plus size={14} />} onClick={() => { save.reset(); setForm({}) }}>Add zone</Button>
        </>}>
        {site.zones.length === 0 ? <p className={s.muted}>No zones yet.</p> : (
          <table className={s.mini}>
            <thead><tr><th>Zone</th><th>Type</th><th>Category</th><th className={t.num}>Capacity</th><th /></tr></thead>
            <tbody>
              {site.zones.map(z => (
                <tr key={z.id}>
                  <td><strong>{z.code}</strong> {z.name}</td><td>{z.kind}</td><td>{z.category ?? '—'}</td><td className={t.num}>{fmt.number(z.capacityM3)} m³</td>
                  <td className={t.num}>
                    <Button size="sm" variant="ghost" icon={<Pencil size={13} />} aria-label={`Edit zone ${z.code}`} onClick={() => { save.reset(); setForm({ zone: z }) }} />
                    <Button size="sm" variant="ghost" icon={<Trash2 size={13} />} aria-label={`Delete zone ${z.code}`} loading={del.isPending && del.variables?.id === z.id}
                      onClick={() => del.mutate({ id: z.id, parentId: siteId }, { onSuccess: () => toast.success(`Deleted zone ${z.code}`) })} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Modal>
      {form && (
        <RecordForm open title={form.zone ? `Edit zone ${form.zone.code}` : `Add a zone to ${site.code}`} fields={fields} editing={!!form.zone}
          initial={{ code: form.zone?.code ?? '', name: form.zone?.name ?? '', kind: form.zone?.kind ?? 'Storage', capacityM3: s0(form.zone?.capacityM3), category: form.zone?.category ?? '' }}
          submitLabel={form.zone ? 'Save' : 'Add zone'} onClose={() => setForm(null)} pending={save.isPending} error={save.error}
          onSubmit={v => save.mutate({ id: form.zone?.id, parentId: siteId, body: { code: str(v.code), name: str(v.name), kind: str(v.kind), capacityM3: num(v.capacityM3), category: str(v.category) || null } },
            { onSuccess: () => { toast.success(form.zone ? 'Zone saved' : 'Zone added'); setForm(null) } })} />
      )}
      {importing && imports.data && <ImportDialog workspaceId={workspaceId} kind={imports.data.find(k => k.kind === 'zones')!} onClose={() => setImporting(false)} />}
    </>
  )
}

// ── Stock policies ──────────────────────────────────────────────────────────────────────────────────────

function PoliciesTab({ workspaceId, canManage }: { workspaceId: string; canManage: boolean }) {
  const policies = useStockPolicies(workspaceId)
  const sites = useMasterList(workspaceId, 'sites')
  const products = useMasterList(workspaceId, 'products')
  const imports = useImportKinds(workspaceId)
  const set = useSetPolicy(workspaceId)
  const [q, setQ] = useState('')
  const [form, setForm] = useState<{ record?: StockPolicyRecord } | null>(null)
  const [importing, setImporting] = useState(false)
  const rows = useMemo(() => {
    const needle = q.trim().toLowerCase()
    return (policies.data ?? []).filter(p => !needle || `${p.warehouseCode} ${p.sku} ${p.productName}`.toLowerCase().includes(needle))
  }, [policies.data, q])
  const blocked = (sites.data?.length ?? 0) === 0 || (products.data?.length ?? 0) === 0
  const fields: FieldDef[] = [
    { key: 'warehouseId', label: 'Site', type: 'select', required: true, lockedOnEdit: true, options: (sites.data ?? []).map(x => ({ value: x.id, label: `${x.code} · ${x.name}` })) },
    { key: 'productId', label: 'Product', type: 'select', required: true, lockedOnEdit: true, options: (products.data ?? []).map(p => ({ value: p.id, label: `${p.sku} · ${p.name}` })) },
    { key: 'safetyStock', label: 'Safety stock (units)', type: 'number', required: true, integer: true, hint: 'Below this, the position is critical.' },
    { key: 'reorderPoint', label: 'Reorder point (units)', type: 'number', required: true, integer: true, hint: 'At or below this, replenish. Must be ≥ safety stock.' },
  ]
  if (policies.error) return <EmptyState title="Could not load stock policies">{errorMessage(policies.error)}</EmptyState>
  return (
    <>
      <div className={s.toolbar}>
        <input className={inputClass} placeholder="Search site or SKU…" aria-label="Search stock policies" value={q} onChange={e => setQ(e.target.value)} />
        {canManage && (
          <div className={s.actions}>
            {imports.data?.find(k => k.kind === 'stock-policies') && <Button icon={<FileUp size={14} />} onClick={() => setImporting(true)}>Import CSV</Button>}
            <Button variant="primary" icon={<Plus size={14} />} disabled={blocked} onClick={() => { set.reset(); setForm({}) }}>Set a policy</Button>
          </div>
        )}
      </div>
      {blocked && canManage && <p className={s.notice}>Add sites and products first; a policy says which products a site stocks.</p>}
      <div className={t.wrap}>
        <table className={t.table}>
          <thead><tr><th>Site</th><th>Product</th><th className={t.num}>On hand</th><th className={t.num}>Safety stock</th><th className={t.num}>Reorder point</th>
            <th className={t.num}>Demand / day</th>{canManage && <th className={t.num}>Actions</th>}</tr></thead>
          <tbody>
            {policies.isLoading && <tr><td colSpan={7}><Skeleton h={14} /></td></tr>}
            {!policies.isLoading && rows.length === 0 && (
              <tr><td colSpan={7}><EmptyState icon={<Database size={18} />} title={q ? 'Nothing matches' : 'No stock policies yet'}>
                {q ? 'Try another search.' : 'Set a safety stock and reorder point for each product a site carries.'}
              </EmptyState></td></tr>
            )}
            {rows.map(p => (
              <tr key={p.id}>
                <td><strong>{p.warehouseCode}</strong></td>
                <td><div className={t.product}><span className="mono">{p.sku}</span><small>{p.productName}</small></div></td>
                <td className={t.num}>{fmt.number(p.onHand)}</td><td className={t.num}>{fmt.number(p.safetyStock)}</td><td className={t.num}>{fmt.number(p.reorderPoint)}</td>
                <td className={t.num}>{p.averageDailyDemand ? fmt.decimal(p.averageDailyDemand) : <span className={s.muted}>no sales yet</span>}</td>
                {canManage && <td className={t.num}><Button size="sm" variant="ghost" icon={<Pencil size={13} />} aria-label={`Edit policy ${p.warehouseCode} ${p.sku}`}
                  onClick={() => { set.reset(); setForm({ record: p }) }}>Edit</Button></td>}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {form && (
        <RecordForm open title={form.record ? `Policy for ${form.record.sku} at ${form.record.warehouseCode}` : 'Set a stock policy'} fields={fields}
          editing={!!form.record} submitLabel="Save policy" onClose={() => setForm(null)} pending={set.isPending} error={set.error}
          initial={{ warehouseId: form.record?.warehouseId ?? '', productId: form.record?.productId ?? '', safetyStock: s0(form.record?.safetyStock), reorderPoint: s0(form.record?.reorderPoint) }}
          onSubmit={v => set.mutate({ warehouseId: str(v.warehouseId), productId: str(v.productId), safetyStock: num(v.safetyStock) ?? 0, reorderPoint: num(v.reorderPoint) ?? 0 },
            { onSuccess: () => { toast.success('Policy saved'); setForm(null) } })} />
      )}
      {importing && imports.data && <ImportDialog workspaceId={workspaceId} kind={imports.data.find(k => k.kind === 'stock-policies')!} onClose={() => setImporting(false)} />}
    </>
  )
}
