import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { AlertTriangle, Calculator, Play, Send } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import { useWorkspace } from '@/app/workspace'
import { Badge, Button, EmptyState, Field, Panel, Segmented, Skeleton, cx, inputClass, selectClass } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { useMasterList } from '@/features/masterdata/api'
import { useTwin } from '@/features/twin/store'
import { OptionDetail, OptionsTable } from '@/features/directives/DirectiveView'
import c from '@/features/directives/command.module.css'
import o from '@/features/operations/ops.module.css'
import { useCreateOptimization, useForecastRuns, useMlStatus, useOptimizationRun, useOptimizationRuns, useProposeOptimization,
  type OptimizationRun, type SupplierTerms } from './api'
import s from './intelligence.module.css'

type Kind = 'transfers' | 'procurement' | 'logistics'
const KINDS: { value: Kind; label: string; text: string }[] = [
  { value: 'transfers', label: 'Transfers', text: 'Move surplus stock between sites on free trucks, trading transport cost against the margin lost to stock-outs.' },
  { value: 'procurement', label: 'Procurement', text: 'Choose suppliers and quantities for the forecast’s recommended orders, within lead times, minimum orders, capacity and budget.' },
  { value: 'logistics', label: 'Logistics', text: 'Assign trucks to planned shipments and consolidate loads on the same lane. Single-trip assignment, not multi-stop routing. Advisory.' },
]

/** The solver's status in plain words. "Optimal" only when the solver proved it. */
export function SolverBadge({ status, proven, gap }: { status: string | null; proven: boolean; gap: number | null }) {
  if (!status) return null
  if (status === 'OPTIMAL' && proven) return <Badge tone="success">Proven optimal</Badge>
  if (status === 'FEASIBLE') return <Badge tone="warning" title="The solver found a valid plan but did not prove it is the best within the time limit.">Feasible · gap {fmt.percent(gap ?? 0)}</Badge>
  if (status === 'INFEASIBLE') return <Badge tone="danger">Infeasible</Badge>
  if (status === 'UNKNOWN') return <Badge tone="warning">No plan within time limit</Badge>
  return <Badge tone="neutral">{status}</Badge>
}

export default function OptimizationPage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const status = useMlStatus(workspaceId)
  const runs = useOptimizationRuns(workspaceId)
  const runId = params.get('run') ?? runs.data?.items[0]?.id ?? null
  const run = useOptimizationRun(workspaceId, runId)
  const select = (id: string) => setParams(p => { p.set('run', id); return p }, { replace: true })

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Optimization Center</h1>
          <p>Mathematical optimisation (OR-Tools CP-SAT) over this workspace’s records and a stored demand forecast. Every constraint is hard: when a plan
            cannot satisfy them the run says infeasible and why, rather than relaxing one. Plans change nothing until they are proposed and approved.</p>
        </div>
        {status.data && (status.data.reachable ? <Badge tone="live" dot>{status.data.solver ?? 'Solver ready'}</Badge> : <Badge tone="warning">ML service unavailable</Badge>)}
      </header>

      {status.data && !status.data.reachable && (
        <Panel><div className={cx(c.pad, s.notice)}><AlertTriangle size={16} aria-hidden /><div>
          <strong>Optimisation cannot run right now.</strong> {status.data.problem} Directives, approvals and the rest of the workspace are unaffected.
        </div></div></Panel>
      )}

      <div className={s.layout}>
        <div className={s.side}>
          {can(P.intelligenceRun) && <RunForm workspaceId={workspaceId} disabled={!status.data?.reachable} onCreated={select} />}
          <Panel title="Runs" flush>
            {runs.isPending ? <div className={c.pad}><Skeleton h={80} /></div>
              : runs.error ? <div className={c.pad}>{errorMessage(runs.error)}</div>
              : runs.data.items.length === 0 ? <div className={c.pad}><EmptyState icon={<Calculator size={18} />} title="No optimisation runs yet">
                  Transfers and procurement plan against a demand forecast: run one in Demand Intelligence first.</EmptyState></div>
              : (
                <ul className={s.runs}>
                  {runs.data.items.map(r => (
                    <li key={r.id}>
                      <button className={cx(s.runItem, r.id === runId && s.runActive)} onClick={() => select(r.id)} aria-current={r.id === runId}>
                        <span className={s.runTop}><strong className="mono">{r.number}</strong>
                          {r.status === 'Failed' ? <Badge tone="danger">Failed</Badge> : <SolverBadge status={r.solverStatus} proven={r.provenOptimal} gap={r.gap} />}</span>
                        <span className={s.runSub}>{r.kind}{r.forecastRunNumber ? ` · demand from ${r.forecastRunNumber}` : ''}</span>
                        <span className={s.runSub}>{r.totalCost !== null ? `${fmt.inr(r.totalCost)}${r.expectedSavings !== null ? ` · saves ${fmt.inr(r.expectedSavings)}` : ''}` : fmt.dateTime(r.createdAt)}</span>
                      </button>
                    </li>
                  ))}
                </ul>
              )}
          </Panel>
        </div>

        <div className={s.main}>
          {!runId ? null : run.isPending ? <Panel><div className={c.pad}><Skeleton h={220} /></div></Panel>
            : run.error ? <Panel><div className={c.pad}>{errorMessage(run.error)}</div></Panel>
            : <RunView workspaceId={workspaceId} r={run.data} />}
        </div>
      </div>
    </div>
  )
}

function RunForm({ workspaceId, disabled, onCreated }: { workspaceId: string; disabled: boolean; onCreated: (id: string) => void }) {
  const [kind, setKind] = useState<Kind>('transfers')
  const [forecast, setForecast] = useState('')
  const [full, setFull] = useState(false)
  const [budget, setBudget] = useState('')
  const [limit, setLimit] = useState('10')
  const [terms, setTerms] = useState<Record<string, Partial<SupplierTerms>>>({})
  const forecasts = useForecastRuns(workspaceId)
  const suppliers = useMasterList(workspaceId, 'suppliers', kind === 'procurement')
  const create = useCreateOptimization(workspaceId)
  const completed = forecasts.data?.items.filter(f => f.status === 'Completed') ?? []
  const setTerm = (id: string, k: keyof SupplierTerms, v: string) =>
    setTerms(t => ({ ...t, [id]: { ...t[id], [k]: v === '' ? undefined : Number(v) } }))

  return (
    <Panel title="New optimisation">
      <form className={o.form} onSubmit={e => {
        e.preventDefault()
        const supplierTerms = Object.entries(terms)
          .filter(([, t]) => t.minOrderUnits || t.capacityUnits !== undefined || t.orderCost)
          .map(([id, t]) => ({ supplierId: id, minOrderUnits: t.minOrderUnits ?? 0, capacityUnits: t.capacityUnits ?? null, orderCost: t.orderCost ?? 0 }))
        create.mutate({
          kind, forecastRunId: kind === 'logistics' ? null : forecast || null, requireFullCoverage: kind !== 'logistics' && full,
          budget: kind === 'procurement' && budget ? Number(budget) : null, timeLimitSeconds: Number(limit) || 10,
          supplierTerms: kind === 'procurement' ? supplierTerms : [],
        }, {
          onSuccess: r => onCreated(r.run.id),
          onError: e => toast.error('Optimisation did not run', errorMessage(e)),
        })
      }}>
        <Field label="Problem"><Segmented label="Problem" value={kind} onChange={setKind} options={KINDS.map(k => ({ value: k.value, label: k.label }))} /></Field>
        <p className={o.hint}>{KINDS.find(k => k.value === kind)!.text}</p>
        {kind !== 'logistics' && (
          <>
            <Field label="Demand forecast" htmlFor="op-fc"><select id="op-fc" className={selectClass} value={forecast} onChange={e => setForecast(e.target.value)}>
              <option value="">Latest completed{completed[0] ? ` (${completed[0].number}, ${completed[0].horizonDays} d)` : ''}</option>
              {completed.map(f => <option key={f.id} value={f.id}>{f.number} · {f.horizonDays} d · {f.scope}</option>)}
            </select></Field>
            <label className={s.check}><input type="checkbox" checked={full} onChange={e => setFull(e.target.checked)} /> Every need must be covered (infeasible if it cannot)</label>
          </>
        )}
        <div className={o.row2}>
          {kind === 'procurement' && <Field label="Budget (₹, optional)" htmlFor="op-budget"><input id="op-budget" className={inputClass} inputMode="decimal" value={budget}
            onChange={e => setBudget(e.target.value.replace(/[^\d.]/g, ''))} placeholder="No limit" /></Field>}
          <Field label="Solver time limit (s)" htmlFor="op-limit"><input id="op-limit" className={inputClass} inputMode="numeric" value={limit}
            onChange={e => setLimit(e.target.value.replace(/\D/g, ''))} /></Field>
        </div>
        {kind === 'procurement' && (suppliers.data?.length ?? 0) > 0 && (
          <details className={s.terms}>
            <summary>Supplier terms for this run (minimum order, capacity, cost per order line)</summary>
            <table className={o.table}>
              <thead><tr><th>Supplier</th><th className={o.num}>Min order</th><th className={o.num}>Capacity</th><th className={o.num}>₹ / line</th></tr></thead>
              <tbody>{suppliers.data!.map(sp => (
                <tr key={sp.id}><td className="mono">{sp.code}</td>
                  {(['minOrderUnits', 'capacityUnits', 'orderCost'] as const).map(k => (
                    <td key={k} className={o.num}><input aria-label={`${sp.code} ${k}`} className={cx(inputClass, s.cellInput)} inputMode="numeric"
                      value={terms[sp.id]?.[k] ?? ''} onChange={e => setTerm(sp.id, k, e.target.value.replace(/[^\d.]/g, ''))} placeholder={k === 'capacityUnits' ? '∞' : '0'} /></td>
                  ))}
                </tr>
              ))}</tbody>
            </table>
          </details>
        )}
        <div className={o.formFoot}>
          <span className={o.hint}>Changes nothing. Plans go to Approvals.</span>
          <Button type="submit" variant="primary" disabled={disabled || create.isPending} loading={create.isPending}><Play size={14} aria-hidden />Optimise</Button>
        </div>
      </form>
    </Panel>
  )
}

function RunView({ workspaceId, r }: { workspaceId: string; r: OptimizationRun }) {
  const run = r.run
  if (run.status === 'Failed') return <Panel title={`${run.number} failed`}><div className={c.pad}>{r.error}</div></Panel>
  return (
    <>
      <section className={o.kpis} aria-label="Run summary">
        <div className={o.kpi}><span className={o.kpiLabel}>Solver</span><span className={o.kpiValue}><SolverBadge status={run.solverStatus} proven={run.provenOptimal} gap={run.gap} /></span>
          <span className={o.kpiNote}>{r.solverSeconds !== null ? `${fmt.decimal(r.solverSeconds)} s of ${r.timeLimitSeconds} s` : ''}</span></div>
        <Kpi label={run.kind === 'Logistics' ? 'Transport cost' : 'Total cost'} value={run.totalCost !== null ? fmt.inr(run.totalCost) : '—'} note="objective terms, ₹" />
        <Kpi label="Baseline" value={run.baselineCost !== null ? fmt.inr(run.baselineCost) : '—'} note={run.kind === 'Logistics' ? 'one truck per shipment' : 'doing nothing'} />
        <Kpi label="Expected saving" value={run.expectedSavings !== null ? fmt.inr(run.expectedSavings) : '—'} note="baseline − plan" />
      </section>

      <Panel title={`${run.number} · ${run.kind}`} subtitle={r.inputSummary ?? undefined}>
        <div className={c.pad}>
          {r.explanation && <p className={c.rationale}>{r.explanation}</p>}
          {r.scope && <p className={o.hint}>Scope: {r.scope}</p>}
          {r.infeasibility.length > 0 && (
            <div className={s.notice}><AlertTriangle size={16} aria-hidden /><div><strong>Why no plan satisfies every constraint:</strong>
              <ul className={o.assumptions}>{r.infeasibility.map(x => <li key={x}>{x}</li>)}</ul></div></div>
          )}
        </div>
      </Panel>

      {r.plans.length > 0 && (
        <Panel title="Plans" subtitle="The optimised plan, and the cheapest plan that covers every need when the optimum leaves some uncovered">
          <OptionsTable options={r.plans} />
          {r.plans.map(p => <OptionDetail key={p.key} option={p} action={<ProposeButton workspaceId={workspaceId} r={r} optionKey={p.key} />} />)}
          {!r.proposable && r.proposableNote && <p className={cx(o.hint, c.pad)}>{r.proposableNote}</p>}
        </Panel>
      )}
      {r.plans.length === 0 && r.proposableNote && <Panel><div className={cx(c.pad, o.hint)}>{r.proposableNote}</div></Panel>}

      {r.alternatives.some(a => !a.hasPlan) && (
        <Panel title="Alternatives without a plan" flush>
          <ul className={o.assumptions}>{r.alternatives.filter(a => !a.hasPlan).map(a => (
            <li key={a.key}><strong>{a.title}</strong> — {a.status}. {a.detail}{a.infeasibility.length > 0 && <ul>{a.infeasibility.map(x => <li key={x}>{x}</li>)}</ul>}</li>
          ))}</ul>
        </Panel>
      )}

      {r.trips.length > 0 && (
        <Panel title="Truck assignment" subtitle="Advisory: reassign trucks in Logistics" flush>
          <div className={o.tableWrap}><table className={o.table}>
            <thead><tr><th>Truck</th><th>Lane</th><th>Shipments</th><th className={o.num}>Volume</th><th className={o.num}>Fill</th><th className={o.num}>Departs</th><th className={o.num}>Arrives</th><th className={o.num}>Cost</th></tr></thead>
            <tbody>{r.trips.map(t => (
              <tr key={t.vehicle}><td className="mono">{t.vehicle}</td><td>{t.fromCode} → {t.toCode}</td><td className="mono">{t.shipments.join(', ')}</td>
                <td className={o.num}>{fmt.m3(t.volumeM3)}</td><td className={o.num}>{t.utilisation !== null ? fmt.percent(t.utilisation, 0) : '—'}</td>
                <td className={o.num}>+{fmt.hours(t.departureHours)}</td><td className={o.num}>+{fmt.hours(t.arrivalHours)}</td><td className={o.num}>{fmt.inr(t.cost)}</td></tr>
            ))}</tbody>
          </table></div>
          {r.unassigned.length > 0 && <ul className={o.assumptions}>{r.unassigned.map(u => <li key={u.shipment}><strong className="mono">{u.shipment}</strong> not assigned: {u.reasons.join(' ')}</li>)}</ul>}
        </Panel>
      )}

      {r.shortages.length > 0 && (
        <Panel title="Need left uncovered" subtitle="Covering it costs more than the margin it protects, or no feasible source exists" flush>
          <div className={o.tableWrap}><table className={o.table}>
            <thead><tr><th>Position</th><th className={o.num}>Units</th><th className={o.num}>Margin lost</th></tr></thead>
            <tbody>{r.shortages.map(x => <tr key={`${x.warehouseId}-${x.productId}`}><td><strong>{x.sku}</strong><span className={o.sub}>{x.warehouseCode}</span></td>
              <td className={o.num}>{fmt.number(x.units)}</td><td className={o.num}>{fmt.inr(x.lostMargin)}</td></tr>)}</tbody>
          </table></div>
        </Panel>
      )}

      {r.proposals.length > 0 && (
        <Panel title="Proposals from this run" flush>
          <ul className={o.assumptions}>{r.proposals.map(p => (
            <li key={p.id}><Link to={`/w/${workspaceId}/approvals?p=${p.id}`} className="mono">{p.number}</Link> {p.title} — {p.status}{p.outcome ? `: ${p.outcome}` : ''}</li>
          ))}</ul>
        </Panel>
      )}

      <div className={o.grid2}>
        <Panel title="Model" flush>
          {r.objectiveDescription && <p className={cx(c.pad, s.wrap)}><strong>Objective:</strong> {r.objectiveDescription}</p>}
          <div className={o.tableWrap}><table className={o.table}>
            <thead><tr><th>Hard constraint</th><th className={o.num}>Count</th></tr></thead>
            <tbody>{r.constraints.map(k => <tr key={k.name}><td className={s.wrap}><strong>{k.name}</strong><span className={o.sub}>{k.detail}</span></td><td className={o.num}>{k.count ?? '—'}</td></tr>)}</tbody>
          </table></div>
          {r.binding.length > 0 && <><h3 className={cx(s.h3, c.pad)}>Constraints that limited the plan</h3><ul className={o.assumptions}>{r.binding.map(b => <li key={b}>{b}</li>)}</ul></>}
        </Panel>
        <Panel title="Assumptions and traceability" flush>
          <ul className={o.assumptions}>{r.assumptions.map(a => <li key={a}>{a}</li>)}</ul>
          <dl className={s.trace}>
            <dt>Input fingerprint</dt><dd className="mono" title={r.inputFingerprint ?? ''}>{r.inputFingerprint?.slice(0, 16)}…</dd>
            <dt>Objective / bound</dt><dd>{r.objective !== null ? `${fmt.inr(r.objective)} / ${fmt.inr(r.bestBound ?? 0)}` : '—'}</dd>
            <dt>Service version</dt><dd className="mono">{r.serviceVersion ?? '—'}</dd>
            <dt>Requested by</dt><dd>{run.requestedBy}, {fmt.dateTime(run.createdAt)}</dd>
            {run.forecastRunNumber && <><dt>Demand</dt><dd><Link to={`/w/${workspaceId}/intelligence?run=${run.forecastRunId}`} className="mono">{run.forecastRunNumber}</Link></dd></>}
          </dl>
        </Panel>
      </div>
    </>
  )
}

function ProposeButton({ workspaceId, r, optionKey }: { workspaceId: string; r: OptimizationRun; optionKey: string }) {
  const propose = useProposeOptimization(workspaceId, r.run.id)
  const pending = r.proposals.find(p => p.optionKey === optionKey && p.status === 'Pending')
  if (pending) return <Link to={`/w/${workspaceId}/approvals?p=${pending.id}`} className="mono">Awaiting decision as {pending.number}</Link>
  return (
    <span className={s.actions}>
      <PlanLinks workspaceId={workspaceId} r={r} optionKey={optionKey} />
      {r.proposable && <Button size="sm" variant="primary" icon={<Send size={14} />} loading={propose.isPending}
      onClick={() => propose.mutate({ optionKey, note: null }, {
        onSuccess: p => toast.success(`${p.proposal.number} sent for approval`, 'Approvers within their limit can now decide it.'),
        onError: e => toast.error('Could not propose', errorMessage(e)),
      })}>
      Propose for approval
    </Button>}
    </span>
  )
}

function PlanLinks({ workspaceId, r, optionKey }: { workspaceId: string; r: OptimizationRun; optionKey: string }) {
  const navigate = useNavigate()
  const showPlan = useTwin(st => st.showPlan)
  const { can } = useWorkspace()
  const p = r.plans.find(x => x.key === optionKey)
  if (!p) return null
  return (
    <>
      {can(P.intelligenceRun) && <Button size="sm" variant="ghost" onClick={() => navigate(`/w/${workspaceId}/simulation?optimization=${r.run.id}&option=${optionKey}`)}>Simulate risk</Button>}
      {can(P.networkRead) && p.moves.length + p.purchases.length > 0 && (
        <Button size="sm" variant="ghost" onClick={() => {
          showPlan({
            workspaceId, kind: 'optimisation', sourceId: r.run.id, number: r.run.number, headline: p.title, link: `optimization?run=${r.run.id}`,
            warehouseIds: [...new Set([...p.moves.flatMap(m => [m.fromWarehouseId, m.toWarehouseId]), ...p.purchases.map(x => x.warehouseId)])],
            moves: p.moves.map(m => ({ fromId: m.fromWarehouseId, toId: m.toWarehouseId, trucks: m.trucks, units: m.units })),
          })
          navigate(`/w/${workspaceId}/twin`)
        }}>Preview on twin</Button>
      )}
    </>
  )
}

function Kpi({ label, value, note }: { label: string; value: string; note: string }) {
  return <div className={o.kpi}><span className={o.kpiLabel}>{label}</span><span className={o.kpiValue}>{value}</span><span className={o.kpiNote}>{note}</span></div>
}
