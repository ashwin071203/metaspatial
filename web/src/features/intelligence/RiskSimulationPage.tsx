import { useState } from 'react'
import { useNavigate, useParams, useSearchParams } from 'react-router'
import { Dices, Globe2, Play } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import { useWorkspace } from '@/app/workspace'
import { Badge, Button, EmptyState, Field, Panel, Skeleton, cx, inputClass, selectClass } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { useMasterList } from '@/features/masterdata/api'
import { useProposals } from '@/features/approvals/api'
import { useTwin } from '@/features/twin/store'
import { riskText } from '@/features/twin/risk'
import c from '@/features/directives/command.module.css'
import o from '@/features/operations/ops.module.css'
import { useCreateRiskSimulation, useForecastRuns, useOptimizationRuns, useRiskSimulation, useRiskSimulations, type RiskOutcome, type RiskSimulation } from './api'
import { SERIES } from './palette'
import s from './intelligence.module.css'

const pct = (p: number) => fmt.percent(p, 0)
const band = (p: number) => (p >= 0.5 ? 'danger' : p >= 0.2 ? 'warning' : 'success') as 'danger' | 'warning' | 'success'

export default function RiskSimulationPage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const list = useRiskSimulations(workspaceId)
  const id = params.get('sim') ?? list.data?.items[0]?.id ?? null
  const sim = useRiskSimulation(workspaceId, id)
  const select = (v: string) => setParams(p => { p.set('sim', v); p.delete('proposal'); p.delete('optimization'); return p }, { replace: true })

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Risk Simulation</h1>
          <p>The predictive twin: thousands of possible next weeks, each drawing demand from the stored forecast’s uncertainty and delaying arrivals as recorded
            deliveries have been delayed. Compare the network as it is with a proposal or optimisation plan on the same draws. Nothing is changed.</p>
        </div>
      </header>
      <div className={s.layout}>
        <div className={s.side}>
          {can(P.intelligenceRun) && <RunForm workspaceId={workspaceId} onCreated={select} presetProposal={params.get('proposal')}
            presetOptimization={params.get('optimization')} presetOption={params.get('option')} />}
          <Panel title="Simulations" flush>
            {list.isPending ? <div className={c.pad}><Skeleton h={80} /></div>
              : list.error ? <div className={c.pad}>{errorMessage(list.error)}</div>
              : list.data.items.length === 0 ? <div className={c.pad}><EmptyState icon={<Dices size={18} />} title="No simulations yet">
                  Run a demand forecast first; the simulation draws demand from it.</EmptyState></div>
              : (
                <ul className={s.runs}>{list.data.items.map(r => (
                  <li key={r.id}>
                    <button className={cx(s.runItem, r.id === id && s.runActive)} onClick={() => select(r.id)} aria-current={r.id === id}>
                      <span className={s.runTop}><strong className="mono">{r.number}</strong>
                        <Badge tone={r.atRisk > 0 ? 'warning' : 'success'}>{r.atRisk}{r.atRiskWithPlan !== null ? ` → ${r.atRiskWithPlan}` : ''} at risk</Badge></span>
                      <span className={s.runSub}>{r.horizonDays} days · {fmt.number(r.trials)} trials{r.planLabel ? ` · ${r.planLabel}` : ''}</span>
                      <span className={s.runSub}>{fmt.dateTime(r.createdAt)}</span>
                    </button>
                  </li>
                ))}</ul>
              )}
          </Panel>
        </div>
        <div className={s.main}>
          {!id ? null : sim.isPending ? <Panel><div className={c.pad}><Skeleton h={220} /></div></Panel>
            : sim.error ? <Panel><div className={c.pad}>{errorMessage(sim.error)}</div></Panel>
            : <SimulationView workspaceId={workspaceId} r={sim.data} />}
        </div>
      </div>
    </div>
  )
}

function RunForm({ workspaceId, onCreated, presetProposal, presetOptimization, presetOption }: {
  workspaceId: string; onCreated: (id: string) => void; presetProposal: string | null; presetOptimization: string | null; presetOption: string | null
}) {
  const [forecast, setForecast] = useState('')
  const [site, setSite] = useState('')
  const [trials, setTrials] = useState('500')
  const [horizon, setHorizon] = useState('')
  const [shock, setShock] = useState('0')
  const [delay, setDelay] = useState('0')
  const [plan, setPlan] = useState(presetProposal ? `p:${presetProposal}` : presetOptimization ? `o:${presetOptimization}:${presetOption ?? 'optimal'}` : '')
  const [seed, setSeed] = useState('')
  const forecasts = useForecastRuns(workspaceId)
  const sites = useMasterList(workspaceId, 'sites')
  const proposals = useProposals(workspaceId, 'pending')
  const optimisations = useOptimizationRuns(workspaceId)
  const create = useCreateRiskSimulation(workspaceId)
  const completed = forecasts.data?.items.filter(f => f.status === 'Completed') ?? []
  const planRuns = optimisations.data?.items.filter(r => r.status === 'Completed' && r.kind !== 'Logistics' && (r.solverStatus === 'OPTIMAL' || r.solverStatus === 'FEASIBLE')) ?? []

  return (
    <Panel title="New simulation">
      <form className={o.form} onSubmit={e => {
        e.preventDefault()
        const [kind, pid, key] = plan.split(':')
        create.mutate({
          forecastRunId: forecast || null, warehouseId: site || null, trials: Number(trials) || 500, horizonDays: horizon ? Number(horizon) : null,
          demandShockPercent: Number(shock) || 0, supplierDelayDays: Number(delay) || 0,
          proposalId: kind === 'p' ? pid : null, optimizationRunId: kind === 'o' ? pid : null, optionKey: kind === 'o' ? key : null, seed: seed ? Number(seed) : null,
        }, { onSuccess: r => onCreated(r.simulation.id), onError: err => toast.error('Simulation did not run', errorMessage(err)) })
      }}>
        <Field label="Demand forecast" htmlFor="rs-fc"><select id="rs-fc" className={selectClass} value={forecast} onChange={e => setForecast(e.target.value)}>
          <option value="">Latest completed{completed[0] ? ` (${completed[0].number})` : ''}</option>
          {completed.map(f => <option key={f.id} value={f.id}>{f.number} · {f.horizonDays} d · {f.scope}</option>)}
        </select></Field>
        <Field label="Compare with a plan" htmlFor="rs-plan"><select id="rs-plan" className={selectClass} value={plan} onChange={e => setPlan(e.target.value)}>
          <option value="">None — the network as it is</option>
          {(proposals.data ?? []).map(p => <option key={p.id} value={`p:${p.id}`}>{p.number} (pending) · {p.title}</option>)}
          {planRuns.map(r => <option key={r.id} value={`o:${r.id}:optimal`}>{r.number} · {r.kind} plan</option>)}
          {plan.startsWith('p:') && !(proposals.data ?? []).some(p => `p:${p.id}` === plan) && <option value={plan}>Selected proposal</option>}
          {plan.startsWith('o:') && !planRuns.some(r => plan.startsWith(`o:${r.id}`)) && <option value={plan}>Selected optimisation plan</option>}
        </select></Field>
        <div className={o.row2}>
          <Field label="Site" htmlFor="rs-site"><select id="rs-site" className={selectClass} value={site} onChange={e => setSite(e.target.value)}>
            <option value="">All sites</option>{sites.data?.map(x => <option key={x.id} value={x.id}>{x.code}</option>)}</select></Field>
          <Field label="Trials" htmlFor="rs-trials"><select id="rs-trials" className={selectClass} value={trials} onChange={e => setTrials(e.target.value)}>
            {['200', '500', '1000', '2000', '5000'].map(t => <option key={t} value={t}>{fmt.number(Number(t))}</option>)}</select></Field>
        </div>
        <div className={o.row2}>
          <Field label="Demand shock (%)" htmlFor="rs-shock"><input id="rs-shock" className={inputClass} inputMode="numeric" value={shock}
            onChange={e => setShock(e.target.value.replace(/[^\d-]/g, ''))} /></Field>
          <Field label="Extra supplier delay (days)" htmlFor="rs-delay"><input id="rs-delay" className={inputClass} inputMode="numeric" value={delay}
            onChange={e => setDelay(e.target.value.replace(/\D/g, ''))} /></Field>
        </div>
        <div className={o.row2}>
          <Field label="Horizon (days)" htmlFor="rs-h"><input id="rs-h" className={inputClass} inputMode="numeric" value={horizon} placeholder="Forecast’s, up to 30"
            onChange={e => setHorizon(e.target.value.replace(/\D/g, ''))} /></Field>
          <Field label="Seed (optional)" htmlFor="rs-seed"><input id="rs-seed" className={inputClass} inputMode="numeric" value={seed} placeholder="Random"
            onChange={e => setSeed(e.target.value.replace(/\D/g, ''))} /></Field>
        </div>
        <div className={o.formFoot}>
          <span className={o.hint}>Same seed and inputs reproduce a run exactly.</span>
          <Button type="submit" variant="primary" loading={create.isPending} disabled={create.isPending}><Play size={14} aria-hidden />Simulate</Button>
        </div>
      </form>
    </Panel>
  )
}

function SimulationView({ workspaceId, r }: { workspaceId: string; r: RiskSimulation }) {
  const sim = r.simulation
  const showPlan = useTwin(st => st.showPlan)
  const navigate = useNavigate()
  const { can } = useWorkspace()
  const compared = sim.planLabel !== null
  const onTwin = () => {
    showPlan({
      workspaceId, kind: 'simulation', sourceId: sim.id, number: sim.number, link: `simulation?sim=${sim.id}`,
      headline: compared ? `Monte Carlo, ${fmt.number(sim.trials)} trials: as is vs ${sim.planLabel}` : `Monte Carlo, ${fmt.number(sim.trials)} trials, ${sim.horizonDays} days`,
      warehouseIds: [], moves: r.planMoves.map(m => ({ fromId: m.fromWarehouseId, toId: m.toWarehouseId, trucks: m.trucks, units: m.units })),
      risk: r.sites.map(x => ({ warehouseId: x.warehouseId, code: x.warehouseCode, probability: x.maxStockoutProbability, withPlan: x.maxStockoutProbabilityWithPlan })),
    })
    navigate(`/w/${workspaceId}/twin`)
  }
  return (
    <>
      <section className={o.kpis} aria-label="Simulation summary">
        <Kpi label="Positions at risk" value={`${sim.atRisk}${compared ? ` → ${sim.atRiskWithPlan}` : ''}`} note={`of ${fmt.number(sim.positions)}; stock out in ≥ 50% of trials`} />
        <Kpi label="Expected lost units" value={`${fmt.number(sim.expectedLostUnits)}${compared ? ` → ${fmt.number(sim.expectedLostUnitsWithPlan ?? 0)}` : ''}`} note={`over ${sim.horizonDays} days`} />
        <Kpi label="Expected lost margin" value={`${fmt.inrCompact(sim.expectedLostMargin)}${compared ? ` → ${fmt.inrCompact(sim.expectedLostMarginWithPlan ?? 0)}` : ''}`} note="unit price − unit cost" />
        <Kpi label="Trials" value={fmt.number(sim.trials)} note={`seed ${r.seed} · ${fmt.number(r.elapsedMs)} ms`} />
      </section>

      <Panel title={`${sim.number}${compared ? ` · as is vs ${sim.planLabel}` : ''}`}
        actions={can(P.networkRead) && <Button size="sm" icon={<Globe2 size={14} />} onClick={onTwin}>Show on twin</Button>}>
        <RiskCurve r={r} />
      </Panel>

      <Panel title="Sites" subtitle="Worst position per site" flush>
        <div className={o.tableWrap}><table className={o.table}>
          <thead><tr><th>Site</th><th className={o.num}>Positions</th><th>P(stock-out), worst</th><th className={o.num}>At risk</th><th className={o.num}>Expected lost units</th><th className={o.num}>Expected lost margin</th></tr></thead>
          <tbody>{r.sites.map(x => (
            <tr key={x.warehouseId}><td className="mono">{x.warehouseCode}</td><td className={o.num}>{x.positions}</td>
              <td><Badge tone={band(x.maxStockoutProbabilityWithPlan ?? x.maxStockoutProbability)}>{riskText({ probability: x.maxStockoutProbability, withPlan: x.maxStockoutProbabilityWithPlan })}</Badge></td>
              <td className={o.num}>{x.atRisk}{x.atRiskWithPlan !== null && ` → ${x.atRiskWithPlan}`}</td>
              <td className={o.num}>{fmt.number(x.expectedLostUnits)}{x.expectedLostUnitsWithPlan !== null && ` → ${fmt.number(x.expectedLostUnitsWithPlan)}`}</td>
              <td className={o.num}>{fmt.inr(x.expectedLostMargin)}{x.expectedLostMarginWithPlan !== null && ` → ${fmt.inr(x.expectedLostMarginWithPlan)}`}</td></tr>
          ))}</tbody>
        </table></div>
      </Panel>

      <Panel title="Positions" subtitle={`Highest risk first${r.positions.length >= 300 ? ' (top 300)' : ''}`} flush>
        <div className={o.tableWrap}><table className={o.table}>
          <thead><tr><th>Position</th><th className={o.num}>Available</th><th className={o.num}>Inbound</th><th className={o.num}>Demand (mean)</th>
            <th>P(stock-out)</th><th>Typical stock-out day</th><th className={o.num}>Lost units (mean · P90)</th><th className={o.num}>End stock P10–P90</th></tr></thead>
          <tbody>{r.positions.map(p => (
            <tr key={`${p.warehouseId}-${p.productId}`}>
              <td><strong>{p.sku}</strong><span className={o.sub}>{p.warehouseCode} · {p.demandSource}</span></td>
              <td className={o.num}>{fmt.number(p.available)}</td><td className={o.num}>{fmt.number(p.inbound)}</td><td className={o.num}>{fmt.number(p.forecastUnits)}</td>
              <td><Outcome a={p.asIs} b={p.withPlan} /></td>
              <td>{day(p.asIs.medianStockoutDay)}{p.withPlan && ` → ${day(p.withPlan.medianStockoutDay)}`}</td>
              <td className={o.num}>{fmt.number(p.asIs.expectedLostUnits)} · {fmt.number(p.asIs.lostUnitsP90)}{p.withPlan && <span className={o.sub}>with plan {fmt.number(p.withPlan.expectedLostUnits)} · {fmt.number(p.withPlan.lostUnitsP90)}</span>}</td>
              <td className={o.num}>{fmt.number(p.asIs.endStockP10)}–{fmt.number(p.asIs.endStockP90)}</td>
            </tr>
          ))}</tbody>
        </table></div>
      </Panel>

      <Panel title="Method and traceability" flush>
        <ul className={o.assumptions}>{r.method.map(m => <li key={m}>{m}</li>)}</ul>
        <dl className={s.trace}>
          <dt>Input fingerprint</dt><dd className="mono" title={r.inputFingerprint ?? ''}>{r.inputFingerprint?.slice(0, 16)}…</dd>
          <dt>Demand</dt><dd>{r.forecastRunNumber ?? 'Recorded averages (no forecast)'}</dd>
          <dt>Scenario</dt><dd>Demand {r.demandShockPercent >= 0 ? '+' : ''}{r.demandShockPercent}% · supplier delay +{r.supplierDelayDays} d</dd>
          <dt>Requested by</dt><dd>{sim.requestedBy}, {fmt.dateTime(sim.createdAt)}</dd>
        </dl>
      </Panel>
    </>
  )
}

const day = (d: number | null) => (d === null ? 'Not typical' : d === 0 ? 'Today' : `Day ${d}`)

function Outcome({ a, b }: { a: RiskOutcome; b: RiskOutcome | null }) {
  return (
    <span title={`±${pct(a.probabilityMargin)} (95% Monte Carlo margin)`}>
      <Badge tone={band(a.stockoutProbability)}>{pct(a.stockoutProbability)}</Badge>
      {b && <> → <Badge tone={band(b.stockoutProbability)}>{pct(b.stockoutProbability)}</Badge></>}
    </span>
  )
}

/** Share of positions that have stocked out by each day; one or two series on one axis, with a table view. */
function RiskCurve({ r }: { r: RiskSimulation }) {
  const W = 640, H = 200, L = 44, R = 12, T = 12, B = 26
  const pts = r.curve
  const both = pts.some(p => p.stockoutProbabilityWithPlan !== null)
  const max = Math.max(0.05, ...pts.map(p => Math.max(p.stockoutProbability, p.stockoutProbabilityWithPlan ?? 0)))
  const x = (d: number) => L + (pts.length <= 1 ? 0 : (d / (pts.length - 1)) * (W - L - R))
  const y = (v: number) => T + (1 - v / max) * (H - T - B)
  const line = (k: 'stockoutProbability' | 'stockoutProbabilityWithPlan') =>
    pts.map((p, i) => `${i ? 'L' : 'M'}${x(p.day).toFixed(1)},${y(p[k] ?? 0).toFixed(1)}`).join(' ')
  const ticks = [0, max / 2, max]
  return (
    <div className={cx(s.chart, c.pad)}>
      <div className={s.legend} role="list">
        <span role="listitem"><i style={{ background: SERIES.forecast }} aria-hidden />As is</span>
        {both && <span role="listitem"><i style={{ background: SERIES.actual }} aria-hidden />With plan</span>}
      </div>
      <svg viewBox={`0 0 ${W} ${H}`} width="100%" role="img" aria-label="Share of positions stocked out by day">
        {ticks.map(t => <g key={t}><line className={s.grid} x1={L} x2={W - R} y1={y(t)} y2={y(t)} /><text className={s.tick} x={L - 6} y={y(t) + 4} textAnchor="end">{pct(t)}</text></g>)}
        <line className={s.axisBase} x1={L} x2={W - R} y1={H - B} y2={H - B} />
        {pts.filter((_, i) => i % Math.max(1, Math.ceil(pts.length / 8)) === 0).map(p => <text key={p.day} className={s.tick} x={x(p.day)} y={H - 8} textAnchor="middle">d{p.day}</text>)}
        <path d={line('stockoutProbability')} fill="none" stroke={SERIES.forecast} strokeWidth={2} />
        {both && <path d={line('stockoutProbabilityWithPlan')} fill="none" stroke={SERIES.actual} strokeWidth={2} />}
        {pts.map(p => (
          <g key={p.day}>
            <circle cx={x(p.day)} cy={y(p.stockoutProbability)} r={4} fill={SERIES.forecast} className={s.marker}><title>{`Day ${p.day}: ${pct(p.stockoutProbability)} as is`}</title></circle>
            {both && <circle cx={x(p.day)} cy={y(p.stockoutProbabilityWithPlan ?? 0)} r={4} fill={SERIES.actual} className={s.marker}><title>{`Day ${p.day}: ${pct(p.stockoutProbabilityWithPlan ?? 0)} with plan`}</title></circle>}
          </g>
        ))}
      </svg>
      <p className={o.hint}>Expected share of positions in scope that have stocked out by the end of each day.</p>
      <details className={s.tableView}>
        <summary>Table view</summary>
        <div className={s.tableScroll}><table className={s.table}>
          <thead><tr><th>Day</th><th>As is</th>{both && <th>With plan</th>}</tr></thead>
          <tbody>{pts.map(p => <tr key={p.day}><td>{p.day}</td><td>{pct(p.stockoutProbability)}</td>{both && <td>{pct(p.stockoutProbabilityWithPlan ?? 0)}</td>}</tr>)}</tbody>
        </table></div>
      </details>
    </div>
  )
}

function Kpi({ label, value, note }: { label: string; value: string; note: string }) {
  return <div className={o.kpi}><span className={o.kpiLabel}>{label}</span><span className={o.kpiValue}>{value}</span><span className={o.kpiNote}>{note}</span></div>
}
