import { useEffect, useRef, useState } from 'react'
import type { DaySnapshot } from '@/lib/types'
import { fmt } from '@/lib/format'
import s from './studio.module.css'

/** Validated on the dark chart surface (lightness band, chroma, CVD and contrast): lime for the control, pink for the variant. */
export const SERIES = { control: '#7FAE1A', variant: '#F2557F' } as const

const M = { top: 16, right: 64, bottom: 28, left: 44 }
const H = 220

function useWidth<T extends HTMLElement>() {
  const ref = useRef<T>(null)
  const [w, setW] = useState(640)
  useEffect(() => {
    const el = ref.current
    if (!el) return
    const ro = new ResizeObserver(([e]) => setW(Math.max(280, Math.round(e.contentRect.width))))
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

/** Lost sales per day in both worlds. Click a day to move the scrubber there. */
export function LostSalesChart({ control, variant, day, onDay }: { control: DaySnapshot[]; variant: DaySnapshot[]; day: number; onDay: (d: number) => void }) {
  const [ref, width] = useWidth<HTMLDivElement>()
  const [hover, setHover] = useState<number | null>(null)
  const days = control.slice(1) // day 0 is the starting state, before any demand
  const n = days.length
  const max = niceMax(Math.max(...days.map(d => d.lost), ...variant.slice(1).map(d => d.lost)))
  const iw = width - M.left - M.right, ih = H - M.top - M.bottom
  const x = (d: number) => M.left + (n <= 1 ? iw / 2 : ((d - 1) / (n - 1)) * iw)
  const y = (v: number) => M.top + ih - (v / max) * ih
  const path = (series: DaySnapshot[]) => series.slice(1).map((d, i) => `${i ? 'L' : 'M'}${x(d.day).toFixed(1)},${y(d.lost).toFixed(1)}`).join('')
  const ticks = [0, 0.25, 0.5, 0.75, 1].map(f => f * max)
  const active = hover ?? (day >= 1 ? day : null)
  const last = n
  const endC = control[last]?.lost ?? 0, endV = variant[last]?.lost ?? 0
  // Keep the two end labels apart.
  let yC = y(endC), yV = y(endV)
  if (Math.abs(yC - yV) < 14) { const mid = (yC + yV) / 2; const up = endV >= endC; yV = mid + (up ? -7 : 7); yC = mid + (up ? 7 : -7) }

  const dayAt = (clientX: number, el: Element) => {
    const r = el.getBoundingClientRect()
    const px = clientX - r.left
    if (n <= 1) return 1
    return Math.min(n, Math.max(1, Math.round(((px - M.left) / iw) * (n - 1)) + 1))
  }

  return (
    <div className={s.chart} ref={ref}>
      <div className={s.legend} role="list" aria-label="Series">
        <span role="listitem"><i style={{ background: SERIES.control }} aria-hidden />Control (as is)</span>
        <span role="listitem"><i style={{ background: SERIES.variant }} aria-hidden />Scenario</span>
      </div>
      <svg width={width} height={H} role="img" aria-label={`Lost sales per day. Control total ${fmt.number(days.reduce((a, d) => a + d.lost, 0))} units; scenario total ${fmt.number(variant.slice(1).reduce((a, d) => a + d.lost, 0))} units.`}
        onPointerMove={e => setHover(dayAt(e.clientX, e.currentTarget))} onPointerLeave={() => setHover(null)}
        onClick={e => onDay(dayAt(e.clientX, e.currentTarget))}>
        {ticks.map(t => (
          <g key={t}>
            <line x1={M.left} x2={M.left + iw} y1={y(t)} y2={y(t)} className={t === 0 ? s.axisBase : s.grid} />
            <text x={M.left - 8} y={y(t)} className={s.tick} textAnchor="end" dominantBaseline="middle">{fmt.number(Math.round(t))}</text>
          </g>
        ))}
        {days.map(d => (
          <text key={d.day} x={x(d.day)} y={H - 8} className={s.tick} textAnchor="middle">D{d.day}</text>
        ))}
        {active !== null && <line x1={x(active)} x2={x(active)} y1={M.top} y2={M.top + ih} className={s.crosshair} />}
        <path d={path(control)} fill="none" stroke={SERIES.control} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
        <path d={path(variant)} fill="none" stroke={SERIES.variant} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
        {active !== null && [control, variant].map((series, i) => {
          const d = series[active]
          return d ? <circle key={i} cx={x(active)} cy={y(d.lost)} r={4.5} fill={i ? SERIES.variant : SERIES.control} className={s.marker} /> : null
        })}
        <text x={M.left + iw + 8} y={yC} className={s.endLabel} dominantBaseline="middle">{fmt.number(endC)}</text>
        <text x={M.left + iw + 8} y={yV} className={s.endLabel} dominantBaseline="middle">{fmt.number(endV)}</text>
      </svg>
      {active !== null && control[active] && variant[active] && (
        <div className={s.tooltip} style={{ left: Math.min(width - 170, Math.max(0, x(active) + 12)) }} role="status">
          <div className={s.tooltipHead}>Day {active} · {fmt.short(control[active].at)}</div>
          <div><i style={{ background: SERIES.control }} aria-hidden /><b>{fmt.number(control[active].lost)}</b> control</div>
          <div><i style={{ background: SERIES.variant }} aria-hidden /><b>{fmt.number(variant[active].lost)}</b> scenario</div>
        </div>
      )}
      <details className={s.tableView}>
        <summary>Show as table</summary>
        <table className={s.table}>
          <thead><tr><th>Day</th><th>Demand (control)</th><th>Lost (control)</th><th>Demand (scenario)</th><th>Lost (scenario)</th></tr></thead>
          <tbody>
            {days.map(d => (
              <tr key={d.day}><td>D{d.day}</td><td>{fmt.number(d.demand)}</td><td>{fmt.number(d.lost)}</td>
                <td>{fmt.number(variant[d.day]?.demand ?? 0)}</td><td>{fmt.number(variant[d.day]?.lost ?? 0)}</td></tr>
            ))}
          </tbody>
        </table>
      </details>
    </div>
  )
}
