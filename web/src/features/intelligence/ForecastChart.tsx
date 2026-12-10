import { useEffect, useMemo, useRef, useState } from 'react'
import { fmt } from '@/lib/format'
import type { ForecastPoint } from './api'
import s from './intelligence.module.css'
import { SERIES } from './palette'

const M = { top: 14, right: 16, bottom: 28, left: 44 }
const H = 240

function useWidth<T extends HTMLElement>() {
  const ref = useRef<T>(null)
  const [w, setW] = useState(640)
  useEffect(() => {
    const el = ref.current
    if (!el) return
    const ro = new ResizeObserver(([e]) => setW(Math.max(300, Math.round(e.contentRect.width))))
    ro.observe(el)
    return () => ro.disconnect()
  }, [])
  return [ref, w] as const
}

function niceMax(v: number) {
  if (v <= 0) return 10
  const p = 10 ** Math.floor(Math.log10(v))
  return [1, 2, 2.5, 5, 10].map(m => m * p).find(m => m >= v)!
}

const dayNum = (iso: string) => Math.round(Date.parse(iso + 'T00:00:00Z') / 86_400_000)
const label = (n: number) => new Date(n * 86_400_000).toLocaleDateString('en-IN', { day: '2-digit', month: 'short', timeZone: 'UTC' })

interface Row { n: number; actual?: number; backtest?: number; forecast?: number; lower?: number | null; upper?: number | null }

/** Daily units: recorded sales, the backtest forecast for held-out days, and the forecast with its interval. */
export function ForecastChart({ history, backtest, forecast, intervalLevel }: {
  history: { day: string; units: number }[]; backtest: ForecastPoint[]; forecast: ForecastPoint[]; intervalLevel: number
}) {
  const [ref, width] = useWidth<HTMLDivElement>()
  const [hover, setHover] = useState<number | null>(null)

  const rows = useMemo(() => {
    const map = new Map<number, Row>()
    const at = (n: number) => map.get(n) ?? (map.set(n, { n }), map.get(n)!)
    history.forEach(h => { at(dayNum(h.day)).actual = h.units })
    backtest.forEach(b => { const r = at(dayNum(b.day)); r.backtest = b.predicted; if (r.actual === undefined && b.actual !== null) r.actual = b.actual })
    forecast.forEach(f => { const r = at(dayNum(f.day)); r.forecast = f.predicted; r.lower = f.lower; r.upper = f.upper })
    return [...map.values()].sort((a, b) => a.n - b.n)
  }, [history, backtest, forecast])

  if (rows.length === 0) return null
  const first = rows[0].n, last = rows[rows.length - 1].n
  const max = niceMax(Math.max(...rows.flatMap(r => [r.actual ?? 0, r.backtest ?? 0, r.forecast ?? 0, r.upper ?? 0])))
  const iw = width - M.left - M.right, ih = H - M.top - M.bottom
  const x = (n: number) => M.left + (last === first ? iw / 2 : ((n - first) / (last - first)) * iw)
  const y = (v: number) => M.top + ih - (v / max) * ih
  const line = (pts: [number, number][]) => pts.map(([n, v], i) => `${i ? 'L' : 'M'}${x(n).toFixed(1)},${y(v).toFixed(1)}`).join('')
  const actual = line(rows.filter(r => r.actual !== undefined).map(r => [r.n, r.actual!]))
  const bt = line(rows.filter(r => r.backtest !== undefined).map(r => [r.n, r.backtest!]))
  const fc = line(rows.filter(r => r.forecast !== undefined).map(r => [r.n, r.forecast!]))
  const banded = rows.filter(r => r.upper != null && r.lower != null)
  const band = banded.length
    ? `${line(banded.map(r => [r.n, r.upper!]))}L${banded.slice().reverse().map(r => `${x(r.n).toFixed(1)},${y(r.lower!).toFixed(1)}`).join('L')}Z`
    : null
  const today = forecast.length ? dayNum(forecast[0].day) : null
  const ticks = [0, 0.25, 0.5, 0.75, 1].map(f => f * max)
  const xTicks = Array.from({ length: 6 }, (_, i) => Math.round(first + ((last - first) * i) / 5))
  const active = hover === null ? null : rows.reduce((best, r) => (Math.abs(r.n - hover) < Math.abs(best.n - hover) ? r : best), rows[0])

  const at = (clientX: number, el: Element) => {
    const px = clientX - el.getBoundingClientRect().left
    return first + ((px - M.left) / iw) * (last - first)
  }

  return (
    <div className={s.chart} ref={ref}>
      <div className={s.legend} role="list" aria-label="Series">
        <span role="listitem"><i style={{ background: SERIES.actual }} aria-hidden />Actual sales</span>
        <span role="listitem"><i style={{ background: SERIES.forecast }} aria-hidden />Forecast</span>
        {banded.length > 0 && <span role="listitem"><i className={s.bandKey} style={{ background: SERIES.forecast }} aria-hidden />{Math.round(intervalLevel * 100)}% interval</span>}
        {backtest.length > 0 && <span role="listitem"><i className={s.dashKey} style={{ borderColor: SERIES.forecast }} aria-hidden />Backtest (days the model never saw)</span>}
      </div>
      <svg width={width} height={H} role="img"
        aria-label={`Daily units. ${history.length} days of recorded sales; ${forecast.length}-day forecast totalling ${fmt.number(Math.round(forecast.reduce((a, f) => a + f.predicted, 0)))} units.`}
        onPointerMove={e => setHover(at(e.clientX, e.currentTarget))} onPointerLeave={() => setHover(null)}>
        {ticks.map(t => (
          <g key={t}>
            <line x1={M.left} x2={M.left + iw} y1={y(t)} y2={y(t)} className={t === 0 ? s.axisBase : s.grid} />
            <text x={M.left - 8} y={y(t)} className={s.tick} textAnchor="end" dominantBaseline="middle">{fmt.number(Math.round(t))}</text>
          </g>
        ))}
        {xTicks.map(n => <text key={n} x={x(n)} y={H - 8} className={s.tick} textAnchor="middle">{label(n)}</text>)}
        {today !== null && (
          <g>
            <line x1={x(today)} x2={x(today)} y1={M.top} y2={M.top + ih} className={s.today} />
            <text x={x(today) + 4} y={M.top + 10} className={s.todayLabel}>Today</text>
          </g>
        )}
        {band && <path d={band} fill={SERIES.forecast} opacity={0.16} />}
        <path d={actual} fill="none" stroke={SERIES.actual} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
        {bt && <path d={bt} fill="none" stroke={SERIES.forecast} strokeWidth={2} strokeDasharray="5 4" strokeLinejoin="round" />}
        {fc && <path d={fc} fill="none" stroke={SERIES.forecast} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />}
        {active && (
          <g>
            <line x1={x(active.n)} x2={x(active.n)} y1={M.top} y2={M.top + ih} className={s.crosshair} />
            {active.actual !== undefined && <circle cx={x(active.n)} cy={y(active.actual)} r={4.5} fill={SERIES.actual} className={s.marker} />}
            {(active.forecast ?? active.backtest) !== undefined && <circle cx={x(active.n)} cy={y((active.forecast ?? active.backtest)!)} r={4.5} fill={SERIES.forecast} className={s.marker} />}
          </g>
        )}
      </svg>
      {active && (
        <div className={s.tooltip} style={{ left: Math.min(width - 190, Math.max(0, x(active.n) + 12)) }} role="status">
          <div className={s.tooltipHead}>{label(active.n)}</div>
          {active.actual !== undefined && <div><i style={{ background: SERIES.actual }} aria-hidden /><b>{fmt.number(active.actual)}</b> sold</div>}
          {active.backtest !== undefined && <div><i style={{ background: SERIES.forecast }} aria-hidden /><b>{fmt.decimal(active.backtest)}</b> backtest forecast</div>}
          {active.forecast !== undefined && <div><i style={{ background: SERIES.forecast }} aria-hidden /><b>{fmt.decimal(active.forecast)}</b> forecast</div>}
          {active.lower != null && active.upper != null && <div>{fmt.decimal(active.lower)} – {fmt.decimal(active.upper)} interval</div>}
        </div>
      )}
      <details className={s.tableView}>
        <summary>Show as table</summary>
        <div className={s.tableScroll}>
          <table className={s.table}>
            <thead><tr><th>Day</th><th>Sold</th><th>Backtest forecast</th><th>Forecast</th><th>Interval</th></tr></thead>
            <tbody>
              {rows.map(r => (
                <tr key={r.n}><td>{label(r.n)}</td><td>{r.actual ?? '—'}</td><td>{r.backtest !== undefined ? fmt.decimal(r.backtest) : '—'}</td>
                  <td>{r.forecast !== undefined ? fmt.decimal(r.forecast) : '—'}</td>
                  <td>{r.lower != null && r.upper != null ? `${fmt.decimal(r.lower)} – ${fmt.decimal(r.upper)}` : '—'}</td></tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </div>
  )
}
