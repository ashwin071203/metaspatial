import { useParams } from 'react-router'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { useWorkspace } from '@/app/workspace'
import { Badge, Panel, Skeleton, Tip, cx } from '@/components/ui'
import { useFinance, type SpendLine } from './api'
import { PoTable } from './ProcurementPage'
import c from '@/features/directives/command.module.css'
import o from './ops.module.css'

export default function FinancePage() {
  const { workspaceId = '' } = useParams()
  const { ctx } = useWorkspace()
  const q = useFinance(workspaceId)

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Finance</h1>
          <p>{ctx.isSimulated
            ? 'The money side of the simulated run: what was bought and at what landed cost, what trucking cost, what stock-outs cost in margin, and what inventory ties up. Every figure is simulated.'
            : 'What was bought and at what landed cost, what trucking cost, and what inventory ties up, from the purchase orders, shipments and stock recorded in this workspace.'}</p>
        </div>
        {q.data && <Badge tone="live" dot>Simulated · {fmt.short(q.data.periodStart)} → {fmt.short(q.data.periodEnd)}</Badge>}
      </header>

      {q.isPending ? <Panel><div className={c.pad}><Skeleton h={180} /></div></Panel>
        : q.error ? <Panel><div className={c.pad}>{errorMessage(q.error)}</div></Panel>
        : (
          <>
            <section className={o.kpis} aria-label="Finance KPIs">
              <Kpi label="Procurement spend" value={fmt.inrCompact(q.data.kpis.procurementSpend)} note="Goods ordered in the period" />
              <Kpi label="Inbound freight" value={fmt.inrCompact(q.data.kpis.inboundFreight)} note="Supplier delivery charges" />
              <Kpi label="Landed-cost variance" value={`${q.data.kpis.landedCostVariance > 0 ? '+' : ''}${fmt.inrCompact(q.data.kpis.landedCostVariance)}`} note="Goods + freight vs standard cost" />
              <Kpi label="Transport cost" value={fmt.inrCompact(q.data.kpis.transportCost)} note="Departures incl. empty returns" />
              <Kpi label="Lost margin" value={fmt.inrCompact(q.data.kpis.lostMargin)} note="Unserved demand × unit margin" />
              <Kpi label="Inventory value" value={fmt.inrCompact(q.data.kpis.inventoryValue)} note={`${fmt.inrCompact(q.data.kpis.inventoryInTransit)} more on the road`} />
              <Kpi label="Carrying cost / day" value={fmt.inrCompact(q.data.kpis.carryingCostPerDay)} note="On hand and in transit" />
            </section>

            <div className={o.grid2}>
              <Panel title="Spend by supplier" subtitle="Goods + freight, orders placed in the period" flush>
                <Bars lines={q.data.spendBySupplier} unit="PO" empty="No purchase orders in the period." />
              </Panel>
              <Panel title="Spend by category" subtitle="Goods + freight" flush>
                <Bars lines={q.data.spendByCategory} unit="PO" empty="No purchase orders in the period." />
              </Panel>
              <Panel title="Transport cost by lane" subtitle="Per departure, return legs included" flush>
                <Bars lines={q.data.transportByLane} unit="trip" empty="No trucks have left in the period." />
              </Panel>
              <Panel title="Inventory by site" subtitle="At standard cost; lost margin is cumulative for the run" flush className={o.wide}>
                <div className={o.tableWrap}>
                  <table className={o.table}>
                    <thead><tr><th>Site</th><th className={o.num}>Value</th><th className={o.num}>Carrying / day</th><th className={o.num}>Lost margin</th></tr></thead>
                    <tbody>
                      {q.data.sites.map(s => (
                        <tr key={s.code}>
                          <td><strong>{s.code}</strong><span className={o.sub}>{s.name}</span></td>
                          <td className={o.num}>{fmt.inrCompact(s.value)}</td>
                          <td className={o.num}>{fmt.inr(s.carryingCostPerDay)}</td>
                          <td className={cx(o.num, s.lostMargin > 0 && c.neg)}>{fmt.inr(s.lostMargin)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </Panel>
            </div>

            <Panel title="Landed costs" subtitle="Purchase orders placed in the period, newest first (up to 50)" flush>
              {q.data.landedCosts.length === 0 ? <div className={cx(c.pad, c.muted)}>No purchase orders in the period yet. Awarding an RFQ or approving a spot purchase places one.</div>
                : <PoTable rows={q.data.landedCosts} />}
            </Panel>

            <Panel title="How these are calculated">
              <ul className={o.assumptions}>{q.data.assumptions.map(a => <li key={a}>{a}</li>)}</ul>
            </Panel>
          </>
        )}
    </div>
  )
}

function Kpi({ label, value, note }: { label: string; value: string; note: string }) {
  return (
    <div className={o.kpi}>
      <span className={o.kpiLabel}>{label}</span>
      <span className={o.kpiValue}>{value}</span>
      <span className={o.kpiNote}>{note}</span>
    </div>
  )
}

/** One series, so one colour; the value is printed beside every bar and each bar has a hover tip. */
function Bars({ lines, unit, empty }: { lines: SpendLine[]; unit: string; empty: string }) {
  if (lines.length === 0) return <div className={cx(c.pad, c.muted)}>{empty}</div>
  const max = Math.max(...lines.map(l => l.amount), 1)
  return (
    <ul className={o.bars}>
      {lines.map(l => (
        <Tip key={l.key} content={`${l.label}: ${fmt.inr(l.amount)} across ${l.count} ${unit}${l.count === 1 ? '' : 's'}`}>
          <li className={o.bar} tabIndex={0}>
            <span className={o.barLabel}>{l.label}</span>
            <span className={o.barTrack}><span className={o.barFill} style={{ width: `${(l.amount / max) * 100}%` }} /></span>
            <span className={o.barValue}>{fmt.inrCompact(l.amount)}<small>{l.count}</small></span>
          </li>
        </Tip>
      ))}
    </ul>
  )
}
