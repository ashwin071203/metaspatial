import { fmt } from '@/lib/format'
import type { PositionRisk } from '@/lib/types'
import s from './command.module.css'

export const dayText = (d: number | null) => (d === null ? '—' : d === 0 ? 'today' : d === 1 ? 'tomorrow' : `day ${d}`)

export function RiskTable({ risks, limit = 12 }: { risks: PositionRisk[]; limit?: number }) {
  return (
    <div className={s.tableWrap}>
      <table className={s.risks}>
        <caption>Positions projected to fall below safety stock</caption>
        <thead>
          <tr><th scope="col">Site</th><th scope="col">SKU</th><th scope="col">Available</th><th scope="col">Inbound</th><th scope="col">Forecast</th><th scope="col">Below safety</th><th scope="col">Runs out</th><th scope="col">Short</th></tr>
        </thead>
        <tbody>
          {risks.slice(0, limit).map(r => (
            <tr key={`${r.warehouseId}-${r.productId}`}>
              <td className="mono">{r.warehouseCode}</td>
              <td><span className="mono">{r.sku}</span><small className={s.muted}> {r.productName}</small></td>
              <td>{fmt.number(r.available)}</td>
              <td>{fmt.number(r.inbound)}</td>
              <td>{fmt.number(Math.round(r.forecastUnits))}</td>
              <td>{dayText(r.safetyBreachDay)}</td>
              <td className={r.stockoutDay !== null ? s.neg : undefined}>{dayText(r.stockoutDay)}</td>
              <td>{fmt.number(r.shortfall)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {risks.length > limit && <p className={s.muted} style={{ padding: '6px 2px' }}>{risks.length - limit} more positions not shown.</p>}
    </div>
  )
}
