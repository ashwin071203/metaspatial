import { useState } from 'react'
import { useParams, useSearchParams } from 'react-router'
import { AlertTriangle, BrainCircuit, Play } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import { useWorkspace } from '@/app/workspace'
import { Badge, Button, EmptyState, Field, Panel, Segmented, Skeleton, cx, selectClass } from '@/components/ui'
import { useMasterList } from '@/features/masterdata/api'
import c from '@/features/directives/command.module.css'
import o from '@/features/operations/ops.module.css'
import { ForecastChart } from './ForecastChart'
import { useCreateForecast, useForecastEvaluation, useForecastRun, useForecastRuns, useMlStatus, useSeriesDetail, type ForecastRow, type RunStatus } from './api'
import s from './intelligence.module.css'

const HORIZONS = ['7', '14', '30', '90'] as const
const pct = (v: number | null) => (v === null ? '—' : fmt.percent(v))
const statusTone = (st: RunStatus): 'success' | 'danger' | 'info' => (st === 'Completed' ? 'success' : st === 'Failed' ? 'danger' : 'info')
const dayText = (d: number | null) => (d === null ? '—' : d === 0 ? 'Today' : d === 1 ? 'Tomorrow' : `Day ${d}`)

export default function DemandIntelligencePage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const status = useMlStatus(workspaceId)
  const runs = useForecastRuns(workspaceId)
  const runId = params.get('run') ?? runs.data?.items[0]?.id ?? null
  const seriesId = params.get('series')
  const run = useForecastRun(workspaceId, runId)
  const select = (next: Record<string, string | null>) => {
    const p = new URLSearchParams(params)
    Object.entries(next).forEach(([k, v]) => (v ? p.set(k, v) : p.delete(k)))
    setParams(p, { replace: true })
  }
  const completed = run.data?.run.status === 'Completed'
  const activeSeries = seriesId ?? run.data?.series[0]?.id ?? null

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Demand Intelligence</h1>
          <p>Forecasts per product and site from the sales recorded in this workspace. Every model is backtested on days it never saw, the most accurate
            one is used for each position, and the forecast is turned into stock-out risk and a replenishment quantity.</p>
        </div>
        {status.data && (status.data.reachable
          ? <Badge tone="live" dot>Models {status.data.forecastModelVersion}</Badge>
          : <Badge tone="warning">ML service unavailable</Badge>)}
      </header>

      {status.data && !status.data.reachable && (
        <Panel><div className={cx(c.pad, s.notice)}><AlertTriangle size={16} aria-hidden /><div>
          <strong>Forecasts cannot run right now.</strong> {status.data.problem} Recorded operations, approvals and the rest of the workspace are unaffected.
        </div></div></Panel>
      )}

      <div className={s.layout}>
        <div className={s.side}>
          {can(P.intelligenceRun) && <RunForm workspaceId={workspaceId} disabled={!status.data?.reachable} models={status.data?.models ?? []}
            onCreated={id => select({ run: id, series: null })} />}
          <Panel title="Runs" flush>
            {runs.isPending ? <div className={c.pad}><Skeleton h={80} /></div>
              : runs.error ? <div className={c.pad}>{errorMessage(runs.error)}</div>
              : runs.data.items.length === 0 ? <div className={c.pad}><EmptyState icon={<BrainCircuit size={18} />} title="No forecasts yet">
                  Import sales history (Master data → Import, or Inventory) and run a forecast.</EmptyState></div>
              : (
                <ul className={s.runs}>
                  {runs.data.items.map(r => (
                    <li key={r.id}>
                      <button className={cx(s.runItem, r.id === runId && s.runActive)} onClick={() => select({ run: r.id, series: null })} aria-current={r.id === runId}>
                        <span className={s.runTop}><strong className="mono">{r.number}</strong><Badge tone={statusTone(r.status)}>{r.status}</Badge></span>
                        <span className={s.runSub}>{r.horizonDays} days · {r.scope}{r.forcedModel ? ` · ${r.forcedModel}` : ''}</span>
                        <span className={s.runSub}>{r.status === 'Completed' ? `${r.positionsForecast} forecast · ${r.positionsSkipped} skipped · ${r.atRisk} at risk` : fmt.dateTime(r.createdAt)}</span>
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
            : run.data.run.status === 'Failed' ? (
              <Panel title={`${run.data.run.number} failed`}><div className={c.pad}>{run.data.run.error}</div></Panel>
            ) : !completed ? (
              <Panel title={`${run.data.run.number} · ${run.data.run.status}`}><div className={c.pad} role="status">
                Building daily history for {fmt.number(run.data.run.positionsInScope)} positions, backtesting each model and forecasting. This page updates when it finishes.
              </div></Panel>
            ) : (
              <>
                <section className={o.kpis} aria-label="Run summary">
                  <Kpi label="Forecast" value={fmt.number(run.data.run.positionsForecast)} note={`of ${fmt.number(run.data.run.positionsInScope)} positions`} />
                  <Kpi label="At risk" value={fmt.number(run.data.run.atRisk)} note={`stock out within ${run.data.run.horizonDays} days`} />
                  <Kpi label="Skipped" value={fmt.number(run.data.run.positionsSkipped)} note="not enough history (reasons below)" />
                  <Kpi label="History" value={run.data.historyFrom ? `${run.data.historyFrom} → ${run.data.historyTo}` : '—'} note="recorded daily sales (IST)" />
                  <Kpi label="Backtest" value={run.data.backtestTestDays ? `${run.data.backtestFolds} × ${run.data.backtestTestDays} d` : '—'} note={run.data.backtestNote ?? 'folds × held-out days'} />
                </section>

                {run.data.series.length > 0 && <PositionTable rows={run.data.series} active={activeSeries} onSelect={id => select({ series: id })} />}
                {activeSeries && <SeriesPanel workspaceId={workspaceId} runId={run.data.run.id} seriesId={activeSeries} intervalLevel={run.data.intervalLevel} />}
                <EvaluationPanel workspaceId={workspaceId} runId={run.data.run.id} />

                <div className={o.grid2}>
                  {run.data.skipped.length > 0 && (
                    <Panel title="Not forecast" subtitle="What is missing for each position" flush>
                      <div className={o.tableWrap}><table className={o.table}>
                        <thead><tr><th>Position</th><th>Reason</th></tr></thead>
                        <tbody>{run.data.skipped.slice(0, 100).map(k => (
                          <tr key={`${k.warehouseId}-${k.productId}`}><td><strong>{k.sku}</strong><span className={o.sub}>{k.warehouseCode}</span></td><td className={s.wrap}>{k.reason}</td></tr>
                        ))}</tbody>
                      </table></div>
                    </Panel>
                  )}
                  <Panel title="Method and traceability" flush>
                    <ul className={o.assumptions}>{run.data.method.map(m => <li key={m}>{m}</li>)}</ul>
                    <dl className={s.trace}>
                      <dt>Model version</dt><dd className="mono">{run.data.modelVersion}</dd>
                      <dt>Service version</dt><dd className="mono">{run.data.serviceVersion}</dd>
                      <dt>Input fingerprint</dt><dd className="mono" title={run.data.inputFingerprint ?? ''}>{run.data.inputFingerprint?.slice(0, 16)}…</dd>
                      <dt>Requested by</dt><dd>{run.data.run.requestedBy}, {fmt.dateTime(run.data.run.createdAt)}</dd>
                      <dt>Run time</dt><dd>{run.data.elapsedMs !== null ? `${fmt.number(run.data.elapsedMs)} ms in the model service` : '—'}</dd>
                    </dl>
                    {run.data.models.some(m => m.note) && <ul className={o.assumptions}>{run.data.models.filter(m => m.note).map(m => <li key={m.key}><strong>{m.label}:</strong> {m.note}</li>)}</ul>}
                  </Panel>
                </div>
              </>
            )}
        </div>
      </div>
    </div>
  )
}

function RunForm({ workspaceId, disabled, models, onCreated }: { workspaceId: string; disabled: boolean; models: { key: string; label: string }[]; onCreated: (id: string) => void }) {
  const [horizon, setHorizon] = useState<(typeof HORIZONS)[number]>('14')
  const [site, setSite] = useState('')
  const [category, setCategory] = useState('')
  const [model, setModel] = useState('')
  const sites = useMasterList(workspaceId, 'sites')
  const categories = useMasterList(workspaceId, 'categories')
  const create = useCreateForecast(workspaceId)
  return (
    <Panel title="New forecast">
      <form className={o.form} onSubmit={e => {
        e.preventDefault()
        create.mutate({ horizonDays: Number(horizon), warehouseId: site || null, category: category || null, model: model || null }, { onSuccess: r => onCreated(r.run.id) })
      }}>
        <Field label="Horizon"><Segmented label="Horizon in days" value={horizon} onChange={setHorizon} options={HORIZONS.map(h => ({ value: h, label: `${h} d` }))} /></Field>
        <div className={o.row2}>
          <Field label="Site" htmlFor="fc-site"><select id="fc-site" className={selectClass} value={site} onChange={e => setSite(e.target.value)}>
            <option value="">All sites</option>{sites.data?.map(x => <option key={x.id} value={x.id}>{x.code}</option>)}</select></Field>
          <Field label="Category" htmlFor="fc-cat"><select id="fc-cat" className={selectClass} value={category} onChange={e => setCategory(e.target.value)}>
            <option value="">All categories</option>{categories.data?.map(x => <option key={x.id} value={x.name}>{x.name}</option>)}</select></Field>
        </div>
        <Field label="Model" htmlFor="fc-model"><select id="fc-model" className={selectClass} value={model} onChange={e => setModel(e.target.value)}>
          <option value="">Best per position (backtested)</option>{models.map(m => <option key={m.key} value={m.key}>Compare: {m.label} everywhere</option>)}</select></Field>
        <div className={o.formFoot}>
          <span className={o.hint}>Uses recorded sales up to yesterday.</span>
          <Button type="submit" variant="primary" disabled={disabled || create.isPending}><Play size={14} aria-hidden />Run forecast</Button>
        </div>
      </form>
    </Panel>
  )
}

function PositionTable({ rows, active, onSelect }: { rows: ForecastRow[]; active: string | null; onSelect: (id: string) => void }) {
  return (
    <Panel title="Positions by stock-out risk" subtitle="Click a row for its forecast, accuracy and explanation" flush>
      <div className={o.tableWrap}><table className={o.table}>
        <thead><tr><th>Position</th><th>Model</th><th className={o.num}>WAPE</th><th className={o.num}>vs 28-day avg</th><th className={o.num}>Forecast</th>
          <th className={o.num}>Available</th><th className={o.num}>Inbound</th><th>Stock-out</th><th className={o.num}>Order</th></tr></thead>
        <tbody>{rows.slice(0, 200).map(r => (
          <tr key={r.id} className={cx(s.clickable, r.id === active && o.recommended)} onClick={() => onSelect(r.id)} tabIndex={0}
            onKeyDown={e => { if (e.key === 'Enter') onSelect(r.id) }} aria-selected={r.id === active}>
            <td><strong>{r.sku}</strong><span className={o.sub}>{r.warehouseCode} · {r.productName}</span></td>
            <td>{r.modelLabel}{r.weeklyPattern && <span className={o.sub}>weekly pattern</span>}</td>
            <td className={o.num}>{pct(r.wape)}</td>
            <td className={o.num}>{pct(r.movingAverageWape)}</td>
            <td className={o.num}>{fmt.number(r.forecastUnits)}{r.forecastUpperUnits !== null && <span className={o.sub}>up to {fmt.number(r.forecastUpperUnits)}</span>}</td>
            <td className={o.num}>{fmt.number(r.available)}</td>
            <td className={o.num}>{fmt.number(r.inbound)}</td>
            <td>{r.stockoutDay !== null ? <Badge tone="danger">{dayText(r.stockoutDay)}</Badge>
              : r.stockoutDayHigh !== null ? <Badge tone="warning">Possible {dayText(r.stockoutDayHigh).toLowerCase()}</Badge> : <Badge tone="success">Covered</Badge>}</td>
            <td className={o.num}>{r.recommendedOrderUnits > 0 ? fmt.number(r.recommendedOrderUnits) : '—'}</td>
          </tr>
        ))}</tbody>
      </table></div>
    </Panel>
  )
}

function SeriesPanel({ workspaceId, runId, seriesId, intervalLevel }: { workspaceId: string; runId: string; seriesId: string; intervalLevel: number }) {
  const q = useSeriesDetail(workspaceId, runId, seriesId)
  if (q.isPending) return <Panel><div className={c.pad}><Skeleton h={260} /></div></Panel>
  if (q.error) return <Panel><div className={c.pad}>{errorMessage(q.error)}</div></Panel>
  const d = q.data
  const maxAttr = Math.max(...d.attributions.map(a => a.meanAbsContribution), 1e-9)
  return (
    <Panel title={`${d.row.sku} at ${d.row.warehouseCode}`} subtitle={`${d.row.modelLabel} — ${d.selectionReason}`}>
      <div className={s.seriesBody}>
        <ForecastChart history={d.history} backtest={d.backtest} forecast={d.forecast} intervalLevel={intervalLevel} />
        {d.intervalNote && <p className={o.hint}>{d.intervalNote}</p>}
        <div className={o.grid2}>
          <div>
            <h3 className={s.h3}>Backtest accuracy by model</h3>
            <div className={o.tableWrap}><table className={o.table}>
              <thead><tr><th>Model</th><th className={o.num}>WAPE</th><th className={o.num}>MAE</th><th className={o.num}>RMSE</th><th className={o.num}>MASE</th><th className={o.num}>Bias</th></tr></thead>
              <tbody>{d.scores.map(m => (
                <tr key={m.model} className={cx(m.selected && o.recommended)}>
                  <td>{m.label}{m.selected && <span className={o.sub}>used for this position</span>}</td>
                  <td className={o.num}>{pct(m.wape)}</td><td className={o.num}>{fmt.decimal(m.mae)}</td><td className={o.num}>{fmt.decimal(m.rmse)}</td>
                  <td className={o.num}>{m.mase === null ? '—' : fmt.decimal(m.mase)}</td><td className={o.num}>{m.bias > 0 ? '+' : ''}{fmt.decimal(m.bias)}</td>
                </tr>
              ))}</tbody>
            </table></div>
          </div>
          <div>
            <h3 className={s.h3}>What drives this forecast</h3>
            {d.attributions.length === 0
              ? <p className={o.hint}>{d.row.modelLabel} has no per-feature attribution. Run a comparison with XGBoost to see one.</p>
              : (
                <>
                  <ul className={o.bars}>{d.attributions.slice(0, 7).map(a => (
                    <li key={a.feature} className={o.bar} title={a.description}>
                      <span className={o.barLabel}>{a.description}</span>
                      <span className={o.barTrack}><span className={o.barFill} style={{ width: `${(a.meanAbsContribution / maxAttr) * 100}%` }} /></span>
                      <span className={o.barValue}>{a.meanContribution > 0 ? '+' : ''}{fmt.decimal(a.meanContribution)}<small>units/day</small></span>
                    </li>
                  ))}</ul>
                  <p className={o.hint}>{d.attributionMethod}: average contribution of each model input to the daily forecast, from a base of {fmt.decimal(d.attributionBase ?? 0)} units/day.
                    Bar length is the average size of the effect; the number is its average direction.</p>
                </>
              )}
          </div>
        </div>
        <div className={o.grid2}>
          <div>
            <h3 className={s.h3}>Replenishment</h3>
            <p className={s.big}>{d.row.recommendedOrderUnits > 0 ? `Order ${fmt.number(d.row.recommendedOrderUnits)} units` : 'No order needed'}</p>
            <p className={o.hint}>{d.replenishmentBasis}</p>
          </div>
          <div>
            <h3 className={s.h3}>Patterns and unusual days</h3>
            <p className={o.hint}>{d.row.weeklyPattern ? `Weekly pattern detected (lag-7 autocorrelation ${fmt.decimal(d.weeklyAcf ?? 0)}).` : 'No significant weekly pattern.'}</p>
            {d.unusualDays.length === 0 ? <p className={o.hint}>No unusual days in the history.</p> : (
              <ul className={s.unusual}>{d.unusualDays.slice(-8).map(u => <li key={u.day}><span className="mono">{u.day}</span> {fmt.number(u.units)} units <span className={o.sub}>{u.robustZ > 0 ? 'far above' : 'far below'} typical (robust z {fmt.decimal(u.robustZ)})</span></li>)}</ul>
            )}
          </div>
        </div>
      </div>
    </Panel>
  )
}

function EvaluationPanel({ workspaceId, runId }: { workspaceId: string; runId: string }) {
  const q = useForecastEvaluation(workspaceId, runId, true)
  if (!q.data || q.data.models.length === 0) return null
  return (
    <Panel title="Model comparison" subtitle={`Pooled over the ${q.data.comparedPositions} position(s) where every model was backtested`} flush>
      <div className={o.tableWrap}><table className={o.table}>
        <thead><tr><th>Model</th><th className={o.num}>WAPE</th><th className={o.num}>MAE</th><th className={o.num}>RMSE</th><th className={o.num}>MASE</th><th className={o.num}>Bias</th><th className={o.num}>Chosen for</th></tr></thead>
        <tbody>{q.data.models.map((m, i) => (
          <tr key={m.model} className={cx(i === 0 && o.recommended)}>
            <td>{m.label}</td><td className={o.num}>{pct(m.wape)}</td><td className={o.num}>{fmt.decimal(m.mae)}</td><td className={o.num}>{fmt.decimal(m.rmse)}</td>
            <td className={o.num}>{m.mase === null ? '—' : fmt.decimal(m.mase)}</td><td className={o.num}>{m.bias > 0 ? '+' : ''}{fmt.decimal(m.bias)}</td>
            <td className={o.num}>{fmt.number(m.timesSelected)}</td>
          </tr>
        ))}</tbody>
      </table></div>
      <ul className={o.assumptions}>{q.data.definitions.map(t => <li key={t}>{t}</li>)}</ul>
    </Panel>
  )
}

function Kpi({ label, value, note }: { label: string; value: string; note: string }) {
  return <div className={o.kpi}><span className={o.kpiLabel}>{label}</span><span className={o.kpiValue}>{value}</span><span className={o.kpiNote}>{note}</span></div>
}
