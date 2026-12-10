import { fmt } from '@/lib/format'
import type { PlannedMove, PlannedPurchase, PositionRisk } from '@/lib/types'
import { RiskTable } from './RiskTable'
import s from './command.module.css'

/* Shapes of each agent's recorded output (see Workforce.cs). Fields are read defensively; unknown shapes fall back to JSON. */
interface ScopeOut { positions: number; skus: number; sites: string[]; horizon: number }
interface ForecastOut { totalUnits: number; daily: number[]; byWarehouse: { code: string; units: number }[]; method: string; surgePercent: number }
interface ProjectionOut { atRisk: number; stockouts: number; projectedLostUnits: number; totalShortfall: number; risks: PositionRisk[]; assumption: string }
interface LogisticsOut { moves?: PlannedMove[]; residual?: number; caveats?: string[]; reason?: string }
interface ProcurementOut { purchases: PlannedPurchase[]; terms?: string }
interface Evaluation { key: string; transportCost: number; purchaseCost: number; purchasePremium: number; totalCost: number; lostUnits: number; marginProtected: number; netBenefit: number; withinBudget: boolean }
interface FinanceOut { evaluations: Evaluation[]; budget: number | null; method: string }

export function AgentOutput({ taskKey, output }: { taskKey: string; output: unknown }) {
  const o = output as Record<string, unknown>
  switch (taskKey) {
    case 'scope': {
      const v = o as unknown as ScopeOut
      return <Facts items={[['Positions', fmt.number(v.positions)], ['SKUs', fmt.number(v.skus)], ['Sites', v.sites.join(', ')], ['Horizon', `${v.horizon} days`]]} />
    }
    case 'forecast': {
      const v = o as unknown as ForecastOut
      const max = Math.max(1, ...v.daily)
      return (
        <div className={s.output}>
          <div className={s.bars} role="img" aria-label={`Daily forecast over ${v.daily.length} days, peak ${fmt.number(max)} units`}>
            {v.daily.map((u, i) => <span key={i} style={{ height: `${(u / max) * 100}%` }} title={`Day ${i}: ${fmt.number(u)} units`} />)}
          </div>
          <Facts items={v.byWarehouse.map(w => [w.code, `${fmt.number(w.units)} units`])} />
          <p className={s.method}>{v.method}</p>
        </div>
      )
    }
    case 'projection': {
      const v = o as unknown as ProjectionOut
      return (
        <div className={s.output}>
          <Facts items={[['Below safety stock', fmt.number(v.atRisk)], ['Stock out', fmt.number(v.stockouts)], ['Demand lost', `${fmt.number(v.projectedLostUnits)} units`], ['Total shortfall', `${fmt.number(v.totalShortfall)} units`]]} />
          {v.risks.length > 0 && <RiskTable risks={v.risks} limit={8} />}
          <p className={s.method}>{v.assumption}</p>
        </div>
      )
    }
    case 'logistics': {
      const v = o as unknown as LogisticsOut
      if (!v.moves?.length) return <p className={s.method}>{v.reason ?? 'No transfers proposed.'}</p>
      return (
        <div className={s.output}>
          <ul className={s.moves}>
            {v.moves.map(m => (
              <li key={`${m.fromCode}-${m.toCode}`}>
                <span className={s.route}><span className="mono">{m.fromCode}</span> → <span className="mono">{m.toCode}</span></span>
                <span>{m.trucks} truck{m.trucks === 1 ? '' : 's'} · {fmt.number(m.units)} units · {fmt.inr(m.cost)}</span>
              </li>
            ))}
          </ul>
          {!!v.residual && <p className={s.method}>{fmt.number(v.residual)} units of shortfall left for procurement.</p>}
        </div>
      )
    }
    case 'procurement': {
      const v = o as unknown as ProcurementOut
      if (!v.purchases?.length) return <p className={s.method}>No purchases proposed.</p>
      return (
        <div className={s.output}>
          <ul className={s.moves}>
            {v.purchases.map(p => (
              <li key={`${p.warehouseCode}-${p.sku}`}><span className={s.route}><span className="mono">{p.sku}</span> → <span className="mono">{p.warehouseCode}</span></span><span>{fmt.number(p.units)} units · {fmt.inr(p.cost)}</span></li>
            ))}
          </ul>
          {v.terms && <p className={s.method}>{v.terms}</p>}
        </div>
      )
    }
    case 'finance': {
      const v = o as unknown as FinanceOut
      return (
        <div className={s.output}>
          <div className={s.tableWrap}>
            <table className={s.risks}>
              <thead><tr><th scope="col">Option</th><th scope="col">Spend</th><th scope="col">Premium</th><th scope="col">Lost units</th><th scope="col">Protected</th><th scope="col">Net</th><th scope="col">Budget</th></tr></thead>
              <tbody>
                {v.evaluations.map(e => (
                  <tr key={e.key}>
                    <td className="mono">{e.key}</td><td>{fmt.inr(e.totalCost)}</td><td>{fmt.inr(e.purchasePremium)}</td><td>{fmt.number(e.lostUnits)}</td>
                    <td>{fmt.inr(e.marginProtected)}</td><td className={e.netBenefit > 0 ? s.pos : e.netBenefit < 0 ? s.neg : undefined}>{fmt.inr(e.netBenefit)}</td>
                    <td>{e.withinBudget ? 'within' : <span className={s.neg}>over</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className={s.method}>{v.method}{v.budget !== null ? ` Budget: ${fmt.inr(v.budget)}.` : ' No budget was set.'}</p>
        </div>
      )
    }
    default:
      return <pre className={s.json}>{JSON.stringify(output, null, 2)}</pre>
  }
}

function Facts({ items }: { items: [string, string][] }) {
  return (
    <dl className={s.facts}>
      {items.map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}
    </dl>
  )
}
