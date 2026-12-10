import { useMemo, useState } from 'react'
import { useParams, useSearchParams } from 'react-router'
import { Bookmark, CloudLightning, FlaskConical, Plus, RotateCcw, Trash2, X } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { useNetwork } from '@/lib/queries'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import type { DisruptionKind, DisruptionSpec, Lane, LiveDisruption, ScenarioSummary, WarehouseSummary } from '@/lib/types'
import { Badge, Button, EmptyState, Field, Panel, Skeleton, cx, inputClass, selectClass } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import {
  CATEGORIES, PRESETS, useCancelDisruption, useCaptureCheckpoint, useCheckpoints, useDeleteCheckpoint, useLiveDisruptions, useRestoreCheckpoint,
  useRunScenario, useScenario, useScenarios,
} from './api'
import { ScenarioResults } from './ScenarioResults'
import c from '@/features/directives/command.module.css'
import s from './studio.module.css'

export default function ScenarioStudioPage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const canRun = can(P.simulationRun)
  const [params, setParams] = useSearchParams()
  const list = useScenarios(workspaceId)
  const selectedId = params.get('s') ?? list.data?.[0]?.id ?? null
  const select = (id: string) => setParams(p => { p.set('s', id); return p }, { replace: true })
  const detail = useScenario(workspaceId, selectedId)
  const [startFrom, setStartFrom] = useState<string | null>(null)

  return (
    <div className={c.page}>
      <header className={cx(c.header, s.noPrint)}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Scenario Studio</h1>
          <p>{ctx.isSimulated
            ? 'Ask "what if?" without touching operations. A scenario copies the network as it is now, or as it was at a checkpoint, and simulates it twice: once as is, once with your disruptions. Then it compares the two. Checkpoints let you rewind the live simulation and replay it.'
            : 'Ask "what if?" without touching your records. A scenario copies your recorded stock, orders and shipments and forecasts them twice with the simulation model: once as is, once with your disruptions. Then it compares the two. Results are forecasts.'}</p>
        </div>
        <Badge tone="info">{ctx.isSimulated ? 'Simulated data' : 'Forecasts'}</Badge>
      </header>

      <div className={c.layout}>
        <div className={cx(c.side, s.side, s.noPrint)}>
          {canRun && <Builder workspaceId={workspaceId} startFrom={startFrom} onStartFrom={setStartFrom} onRan={select} />}
          <Panel title="Scenarios" subtitle="Most recent 100" flush>
            {list.isPending ? <div className={c.pad}><Skeleton h={14} /><Skeleton h={14} w="70%" style={{ marginTop: 10 }} /></div>
              : list.error ? <div className={c.pad}>{errorMessage(list.error)}</div>
              : list.data.length === 0 ? <div className={cx(c.pad, c.muted)}>No scenarios yet.{canRun ? ' Build one above.' : ''}</div>
              : (
                <ul className={c.history}>
                  {list.data.map(x => <ScenarioRow key={x.id} x={x} active={x.id === selectedId} onSelect={() => select(x.id)} />)}
                </ul>
              )}
          </Panel>
          {ctx.isSimulated && <>
            <Checkpoints workspaceId={workspaceId} canRun={canRun} onUse={id => setStartFrom(id)} />
            <LiveDisruptions workspaceId={workspaceId} />
          </>}
        </div>
        <div className={c.main}>
          {selectedId && detail.data ? <ScenarioResults key={selectedId} workspaceId={workspaceId} detail={detail.data} canRun={canRun} />
            : selectedId && detail.error ? <Panel><div className={c.pad}>{errorMessage(detail.error)}</div></Panel>
            : selectedId || list.isPending ? <Skeleton h={420} />
            : (
              <Panel>
                <EmptyState icon={<FlaskConical size={20} />} title="No scenario yet">
                  {canRun ? 'Pick a preset or add disruptions in the builder, then run it to compare the two worlds.' : 'Planners, logistics, finance and directors can run scenarios. Results appear here for everyone with access to the network.'}
                </EmptyState>
              </Panel>
            )}
        </div>
      </div>
    </div>
  )
}

function ScenarioRow({ x, active, onSelect }: { x: ScenarioSummary; active: boolean; onSelect: () => void }) {
  const extra = x.lostUnitsVariant - x.lostUnitsControl
  return (
    <li>
      <button className={cx(c.historyRow, active && c.historyActive)} onClick={onSelect} aria-current={active || undefined}>
        <span className={c.historyTop}>
          <span className={s.number}>{x.number}</span>
          {x.status === 'Failed' ? <Badge tone="danger">Failed</Badge>
            : <span className={cx(s.rowDelta, extra > 0 && s.worse)}>{extra > 0 ? `+${fmt.number(extra)}` : fmt.number(extra)} lost</span>}
        </span>
        <span className={c.historyText}>{x.name}</span>
        <span className={s.rowMeta}>{x.disruptionCount} disruption{x.disruptionCount === 1 ? '' : 's'} · {x.horizonDays} d · {x.createdBy}</span>
      </button>
    </li>
  )
}

// ── Builder ──────────────────────────────────────────────────────────────────────────────────────────

const KIND_LABEL: Record<DisruptionKind, string> = { LaneClosure: 'Lane closure', SupplierDelay: 'Supplier delay', DemandSpike: 'Demand spike' }
const blank = (kind: DisruptionKind): DisruptionSpec => ({ kind, laneId: null, warehouseId: null, category: null, percent: kind === 'DemandSpike' ? 50 : null, startHours: 0, durationHours: 24 })

const laneName = (l: Lane, sites: Map<string, WarehouseSummary>) =>
  `${sites.get(l.originWarehouseId)?.code ?? '?'} ⇄ ${sites.get(l.destinationWarehouseId)?.code ?? '?'}`

function Builder({ workspaceId, startFrom, onStartFrom, onRan }: { workspaceId: string; startFrom: string | null; onStartFrom: (id: string | null) => void; onRan: (id: string) => void }) {
  const { ctx } = useWorkspace()
  const network = useNetwork(workspaceId)
  const checkpoints = useCheckpoints(workspaceId)
  const run = useRunScenario(workspaceId)
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [horizon, setHorizon] = useState(5)
  const [rows, setRows] = useState<DisruptionSpec[]>([])
  const sites = useMemo(() => new Map((network.data?.warehouses ?? []).map(w => [w.id, w])), [network.data])
  const lanes = network.data?.lanes ?? []
  const hubs = (network.data?.warehouses ?? []).filter(w => w.kind === 'Hub')

  const applyPreset = (key: string) => {
    const p = PRESETS.find(x => x.key === key)!
    // Close the hub lane feeding the most stressed regional DC: that is where a closure bites.
    const stress = (w: WarehouseSummary | undefined) => !w ? -1 : (w.health === 'critical' ? 1000 : w.health === 'warning' ? 500 : 0) + w.stockoutCount * 10 + w.criticalCount * 3 + w.lowCount
    const isHub = (id: string) => sites.get(id)?.kind === 'Hub'
    const dcOf = (l: Lane) => sites.get(isHub(l.originWarehouseId) ? l.destinationWarehouseId : l.originWarehouseId)
    const target = lanes.filter(l => isHub(l.originWarehouseId) !== isHub(l.destinationWarehouseId))
      .sort((a, b) => stress(dcOf(b)) - stress(dcOf(a)) || b.activeShipments - a.activeShipments)[0]
    setRows(p.build({ hubId: hubs[0]?.id ?? null, laneId: target?.id ?? null }))
    setName(p.title)
    setDescription(p.blurb)
  }
  const update = (i: number, patch: Partial<DisruptionSpec>) => setRows(r => r.map((x, j) => (j === i ? { ...x, ...patch } : x)))

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    try {
      const d = await run.mutateAsync({ name: name.trim(), description: description.trim() || null, checkpointId: startFrom, horizonDays: horizon, disruptions: rows })
      if (d.scenario.status === 'Failed') toast.error(`${d.scenario.number} failed`, d.error ?? undefined)
      else toast.success(`${d.scenario.number} complete`, `Both worlds simulated in ${fmt.number(d.scenario.runMs)} ms.`)
      onRan(d.scenario.id)
    } catch (err) { toast.error('Scenario not run', errorMessage(err)) }
  }

  return (
    <Panel title="New scenario" subtitle="Two simulations from the same start: as is, and with your disruptions.">
      <form className={s.builder} onSubmit={submit}>
        <div className={s.presets} role="group" aria-label="Presets">
          {PRESETS.map(p => (
            <button type="button" key={p.key} className={s.preset} onClick={() => applyPreset(p.key)} disabled={!network.data}>
              <strong>{p.title}</strong><span>{p.blurb}</span>
            </button>
          ))}
        </div>
        <Field label="Name" htmlFor="scn-name">
          <input id="scn-name" className={inputClass} value={name} onChange={e => setName(e.target.value)} maxLength={100} required placeholder="e.g. Monsoon week" />
        </Field>
        <Field label="Description (optional)" htmlFor="scn-desc">
          <input id="scn-desc" className={inputClass} value={description} onChange={e => setDescription(e.target.value)} maxLength={1000} />
        </Field>
        <div className={s.twoCol}>
          <Field label="Start from" htmlFor="scn-start">
            <select id="scn-start" className={selectClass} value={startFrom ?? ''} onChange={e => onStartFrom(e.target.value || null)}>
              <option value="">{ctx.isSimulated ? 'Live state now' : 'Recorded state now'}</option>
              {checkpoints.data?.map(cp => <option key={cp.id} value={cp.id}>Checkpoint · {cp.name}</option>)}
            </select>
          </Field>
          <Field label="Horizon (days)" htmlFor="scn-horizon">
            <input id="scn-horizon" className={inputClass} type="number" min={1} max={14} value={horizon} onChange={e => setHorizon(Number(e.target.value))} />
          </Field>
        </div>

        <div className={s.rowsHead}>
          <span>Disruptions</span>
          <span className={s.rowsHint}>Times are hours after the start.</span>
        </div>
        {rows.length === 0 && <p className={s.rowsEmpty}>Pick a preset or add a disruption.</p>}
        <ol className={s.rows}>
          {rows.map((r, i) => (
            <li key={i} className={s.row}>
              <div className={s.rowTop}>
                <select className={selectClass} aria-label={`Disruption ${i + 1} kind`} value={r.kind} onChange={e => update(i, blank(e.target.value as DisruptionKind))}>
                  {(Object.keys(KIND_LABEL) as DisruptionKind[]).map(k => <option key={k} value={k}>{KIND_LABEL[k]}</option>)}
                </select>
                <Button type="button" size="sm" variant="ghost" iconOnly icon={<X size={14} />} aria-label={`Remove disruption ${i + 1}`} onClick={() => setRows(x => x.filter((_, j) => j !== i))} />
              </div>
              {r.kind === 'LaneClosure' && (
                <select className={selectClass} aria-label="Lane" value={r.laneId ?? ''} onChange={e => update(i, { laneId: e.target.value || null })} required>
                  <option value="">Choose a lane…</option>
                  {lanes.map(l => <option key={l.id} value={l.id}>{laneName(l, sites)} · {l.corridor}</option>)}
                </select>
              )}
              {r.kind === 'SupplierDelay' && (
                <select className={selectClass} aria-label="Hub" value={r.warehouseId ?? ''} onChange={e => update(i, { warehouseId: e.target.value || null })}>
                  <option value="">All hubs</option>
                  {hubs.map(h => <option key={h.id} value={h.id}>{h.code} · {h.city}</option>)}
                </select>
              )}
              {r.kind === 'DemandSpike' && (
                <div className={s.threeCol}>
                  <label className={s.mini}>+%<input className={inputClass} type="number" min={5} max={300} value={r.percent ?? 50} onChange={e => update(i, { percent: Number(e.target.value) })} /></label>
                  <label className={s.mini}>Category
                    <select className={selectClass} value={r.category ?? ''} onChange={e => update(i, { category: e.target.value || null })}>
                      <option value="">All</option>
                      {CATEGORIES.map(x => <option key={x} value={x}>{x}</option>)}
                    </select>
                  </label>
                  <label className={s.mini}>Site
                    <select className={selectClass} value={r.warehouseId ?? ''} onChange={e => update(i, { warehouseId: e.target.value || null })}>
                      <option value="">All</option>
                      {network.data?.warehouses.map(w => <option key={w.id} value={w.id}>{w.code}</option>)}
                    </select>
                  </label>
                </div>
              )}
              <div className={s.twoCol}>
                <label className={s.mini}>Starts at hour<input className={inputClass} type="number" min={0} max={horizon * 24 - 1} value={r.startHours} onChange={e => update(i, { startHours: Number(e.target.value) })} /></label>
                <label className={s.mini}>Lasts (hours)<input className={inputClass} type="number" min={1} max={720} value={r.durationHours} onChange={e => update(i, { durationHours: Number(e.target.value) })} /></label>
              </div>
            </li>
          ))}
        </ol>
        <div className={s.builderActions}>
          <Button type="button" size="sm" icon={<Plus size={14} />} disabled={rows.length >= 8} onClick={() => setRows(x => [...x, blank('DemandSpike')])}>Add disruption</Button>
          <Button type="submit" variant="primary" icon={<FlaskConical size={15} />} loading={run.isPending} disabled={rows.length === 0 || !name.trim()}>Run scenario</Button>
        </div>
      </form>
    </Panel>
  )
}

// ── Checkpoints ──────────────────────────────────────────────────────────────────────────────────────

function Checkpoints({ workspaceId, canRun, onUse }: { workspaceId: string; canRun: boolean; onUse: (id: string) => void }) {
  const list = useCheckpoints(workspaceId)
  const capture = useCaptureCheckpoint(workspaceId)
  const restore = useRestoreCheckpoint(workspaceId)
  const remove = useDeleteCheckpoint(workspaceId)
  const [name, setName] = useState('')
  const [confirm, setConfirm] = useState<string | null>(null)

  const doCapture = async (e: React.FormEvent) => {
    e.preventDefault()
    try {
      const cp = await capture.mutateAsync({ name: name.trim(), note: null })
      toast.success(`Checkpoint saved at ${fmt.short(cp.simulationTime)}`)
      setName('')
    } catch (err) { toast.error('Checkpoint not saved', errorMessage(err)) }
  }
  const doRestore = async (id: string) => {
    try {
      const st = await restore.mutateAsync(id)
      toast.success('Live simulation rewound', `Paused at ${fmt.dateTime(st.simulationTime)}.`)
      setConfirm(null)
    } catch (err) { toast.error('Not restored', errorMessage(err)) }
  }

  return (
    <Panel title="Checkpoints" subtitle="Saved moments of the live simulation" flush>
      {canRun && (
        <form className={s.capture} onSubmit={doCapture}>
          <input className={inputClass} aria-label="Checkpoint name" placeholder="Name this moment…" value={name} maxLength={80} onChange={e => setName(e.target.value)} />
          <Button type="submit" size="sm" icon={<Bookmark size={14} />} loading={capture.isPending} disabled={!name.trim()}>Save</Button>
        </form>
      )}
      {list.isPending ? <div className={c.pad}><Skeleton h={14} /></div>
        : list.error ? <div className={c.pad}>{errorMessage(list.error)}</div>
        : list.data.length === 0 ? <div className={cx(c.pad, c.muted)}>No checkpoints yet.</div>
        : (
          <ul className={s.cpList}>
            {list.data.map(cp => (
              <li key={cp.id}>
                <div className={s.cpHead}>
                  <strong>{cp.name}</strong>
                  <time dateTime={cp.simulationTime}>{fmt.short(cp.simulationTime)}</time>
                </div>
                <div className={s.rowMeta}>{cp.openShipments} open shipments · {cp.disruptions} disruptions · {cp.createdBy}</div>
                {confirm === cp.id ? (
                  <div className={s.confirm} role="alertdialog" aria-label={`Restore ${cp.name}`}>
                    <p>Rewind the <b>live</b> simulation to this moment? Everything after it is discarded, for everyone in the workspace, and the clock is paused.</p>
                    <div>
                      <Button size="sm" onClick={() => setConfirm(null)}>Cancel</Button>
                      <Button size="sm" variant="danger" loading={restore.isPending} onClick={() => doRestore(cp.id)}>Restore</Button>
                    </div>
                  </div>
                ) : (
                  <div className={s.cpActions}>
                    {canRun && <Button size="sm" variant="ghost" onClick={() => onUse(cp.id)}>Use as start</Button>}
                    {canRun && <Button size="sm" variant="ghost" icon={<RotateCcw size={13} />} onClick={() => setConfirm(cp.id)}>Restore</Button>}
                    {canRun && <Button size="sm" variant="ghost" iconOnly aria-label={`Delete ${cp.name}`} icon={<Trash2 size={13} />}
                      onClick={() => remove.mutate(cp.id, { onError: err => toast.error('Not deleted', errorMessage(err)) })} />}
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
    </Panel>
  )
}

// ── Live disruptions ─────────────────────────────────────────────────────────────────────────────────

const STATUS_TONE: Record<LiveDisruption['status'], 'danger' | 'warning' | 'neutral'> = { Active: 'danger', Scheduled: 'warning', Ended: 'neutral', Cancelled: 'neutral' }

function LiveDisruptions({ workspaceId }: { workspaceId: string }) {
  const list = useLiveDisruptions(workspaceId)
  const cancel = useCancelDisruption(workspaceId)
  return (
    <Panel title={<span className={s.resultTitle}><CloudLightning size={15} aria-hidden /> Live disruptions</span>} subtitle="Injected into the running simulation. A reset clears them." flush>
      {list.isPending ? <div className={c.pad}><Skeleton h={14} /></div>
        : list.error ? <div className={c.pad}>{errorMessage(list.error)}</div>
        : list.data.length === 0 ? <div className={cx(c.pad, c.muted)}>None. Inject a scenario's disruptions from its results.</div>
        : (
          <ul className={s.cpList}>
            {list.data.map(d => (
              <li key={d.id}>
                <div className={s.cpHead}>
                  <strong>{d.label}</strong>
                  <Badge tone={STATUS_TONE[d.status]} dot={d.status === 'Active'} pulse={d.status === 'Active'}>{d.status}</Badge>
                </div>
                <div className={s.rowMeta}>{fmt.short(d.startsAt)} → {fmt.short(d.endsAt)} · {d.createdBy}</div>
                {d.canCancel && (
                  <div className={s.cpActions}>
                    <Button size="sm" variant="ghost" icon={<X size={13} />} loading={cancel.isPending && cancel.variables === d.id}
                      onClick={() => cancel.mutate(d.id, { onError: err => toast.error('Not cancelled', errorMessage(err)) })}>
                      {d.status === 'Active' ? 'End now' : 'Cancel'}
                    </Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
    </Panel>
  )
}
