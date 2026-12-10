import { useEffect, useMemo, useState } from 'react'
import { ArrowDownRight, ArrowUpRight, Download, Minus, Pause, Play, Printer, Radio, TriangleAlert } from 'lucide-react'
import { useNetwork } from '@/lib/queries'
import { errorMessage } from '@/lib/api'
import { fmt, titleCase } from '@/lib/format'
import type { ScenarioDetail, SiteDay, WorldEvent, WorldKpis } from '@/lib/types'
import { Badge, Button, Panel, Skeleton, cx } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { healthColor } from '@/features/twin/geo'
import { reportUrl, useInjectScenario } from './api'
import { LostSalesChart, SERIES } from './LostSalesChart'
import { WorldCanvas } from './SplitWorld'
import s from './studio.module.css'

type Better = 'lower' | 'higher' | 'neutral'
const KPIS: { key: keyof WorldKpis; label: string; format: (v: number) => string; better: Better; hint: string }[] = [
  { key: 'lostUnits', label: 'Lost sales', format: v => `${fmt.number(v)} u`, better: 'lower', hint: 'Customer demand that found no stock' },
  { key: 'fillRate', label: 'Fill rate', format: v => fmt.percent(v), better: 'higher', hint: 'Share of demand served from stock' },
  { key: 'lostMargin', label: 'Margin lost', format: fmt.inrCompact, better: 'lower', hint: 'Lost units × (price − cost)' },
  { key: 'stockoutEvents', label: 'Stockouts', format: v => fmt.number(v), better: 'lower', hint: 'Positions that ran out during the horizon' },
  { key: 'shipmentsDelivered', label: 'Deliveries', format: v => fmt.number(v), better: 'higher', hint: 'Shipments that arrived within the horizon' },
  { key: 'endInventoryValue', label: 'Stock at end', format: fmt.inrCompact, better: 'neutral', hint: 'Inventory value at cost on the last day, on hand and on the road. Higher is not better: unsold stock often means customers went unserved.' },
]

export function ScenarioResults({ workspaceId, detail, canRun }: { workspaceId: string; detail: ScenarioDetail; canRun: boolean }) {
  const { scenario, result } = detail
  const network = useNetwork(workspaceId)
  const inject = useInjectScenario(workspaceId)
  const [day, setDay] = useState(result ? result.control.days.length - 1 : 0)
  const [playing, setPlaying] = useState(false)
  const [confirmInject, setConfirmInject] = useState(false)
  const last = result ? result.control.days.length - 1 : 0

  // Replay: walk the days, then stop on the last one.
  useEffect(() => {
    if (!playing) return
    const id = window.setInterval(() => setDay(d => {
      if (d >= last) { setPlaying(false); return d }
      return d + 1
    }), 1100)
    return () => window.clearInterval(id)
  }, [playing, last])

  if (!result) {
    return (
      <Panel title={`${scenario.number} · ${scenario.name}`}>
        <div className={s.failed}><TriangleAlert size={16} /> This run failed: {detail.error ?? 'unknown error'}</div>
      </Panel>
    )
  }

  const code = new Map(result.sites.map(x => [x.id, x.code]))
  const controlDay = result.control.days[day], variantDay = result.variant.days[day]
  const play = () => { if (day >= last) setDay(0); setPlaying(p => !p) }

  const doInject = async () => {
    try {
      const created = await inject.mutateAsync(scenario.id)
      toast.success(`${created.length} disruption${created.length === 1 ? '' : 's'} injected into the live simulation`)
      setConfirmInject(false)
    } catch (e) { toast.error(errorMessage(e)) }
  }

  return (
    <div className={s.results}>
      <Panel
        title={<span className={s.resultTitle}><span className={s.number}>{scenario.number}</span>{scenario.name}</span>}
        subtitle={`${scenario.startLabel} · ${fmt.dateTime(result.start)} → ${fmt.dateTime(result.end)} · ${scenario.horizonDays}-day horizon · ran in ${fmt.number(scenario.runMs)} ms`}
        actions={
          <div className={cx(s.actions, s.noPrint)}>
            <a className={s.linkBtn} href={reportUrl(workspaceId, scenario.id)} download><Download size={14} /> CSV</a>
            <Button size="sm" icon={<Printer size={14} />} onClick={() => window.print()}>Print</Button>
            {canRun && detail.canInject && !confirmInject && (
              <Button size="sm" variant="primary" icon={<Radio size={14} />} onClick={() => setConfirmInject(true)}>Inject live</Button>
            )}
          </div>
        }>
        {scenario.description && <p className={s.description}>{scenario.description}</p>}
        <ul className={s.disruptionChips} aria-label="Disruptions in this scenario">
          {detail.disruptions.map(d => (
            <li key={d.id} data-kind={d.kind}>
              <strong>{d.label}</strong>
              <span>{fmt.short(d.startsAt)} → {fmt.short(d.endsAt)}</span>
            </li>
          ))}
        </ul>
        {confirmInject && (
          <div className={cx(s.confirm, s.noPrint)} role="alertdialog" aria-label="Inject into the live simulation">
            <p>Apply these {detail.disruptions.length} disruption{detail.disruptions.length === 1 ? '' : 's'} to the <b>live</b> simulation, at the same offsets from the current simulation time? Everyone in this workspace will see them on the twin.</p>
            <div>
              <Button size="sm" onClick={() => setConfirmInject(false)}>Cancel</Button>
              <Button size="sm" variant="danger" loading={inject.isPending} onClick={doInject}>Inject live</Button>
            </div>
          </div>
        )}
        <div className={s.kpis}>
          {KPIS.map(({ key, ...k }) => <KpiDelta key={key} {...k} control={result.control.kpis[key]} variant={result.variant.kpis[key]} />)}
        </div>
      </Panel>

      <Panel title="Split world" subtitle="The same starting state, simulated twice. Scrub or replay the days; both worlds move together."
        className={s.noPrint}>
        <div className={s.scrubber}>
          <Button size="sm" iconOnly aria-label={playing ? 'Pause replay' : 'Replay the days'} icon={playing ? <Pause size={14} /> : <Play size={14} />} onClick={play} />
          <input type="range" min={0} max={last} step={1} value={day} onChange={e => { setPlaying(false); setDay(Number(e.target.value)) }}
            aria-label="Day" aria-valuetext={`Day ${day}`} />
          <output className={s.dayOut}>Day {day}<span>{fmt.short(controlDay.at)}</span></output>
        </div>
        {network.data ? (
          <div className={s.worlds}>
            <WorldCanvas label="Control · as is" tone="control" warehouses={network.data.warehouses} lanes={network.data.lanes} day={controlDay} />
            <WorldCanvas label="Scenario" tone="variant" warehouses={network.data.warehouses} lanes={network.data.lanes} day={variantDay} />
          </div>
        ) : network.error ? <p className={s.muted}>{errorMessage(network.error)}</p> : <Skeleton h={300} />}
        <p className={s.legendNote}>
          Ring = site health (<span style={{ color: healthColor.healthy }}>healthy</span>, <span style={{ color: healthColor.warning }}>warning</span>, <span style={{ color: healthColor.critical }}>critical</span>) · gauge = space in use · broken red lane = closed · trucks = shipments on the road that day.
        </p>
      </Panel>

      <Panel title="Lost sales per day" subtitle="Units of customer demand that found no stock. Simulated data.">
        <LostSalesChart control={result.control.days} variant={result.variant.days} day={day} onDay={d => { setPlaying(false); setDay(d) }} />
      </Panel>

      <Panel title={`Sites on day ${day}`} subtitle="Lost units are cumulative from the start of the run." flush>
        <SiteTable control={controlDay.sites} variant={variantDay.sites} code={code} />
      </Panel>

      <div className={s.eventCols}>
        <EventList title="Control · notable events" events={result.control.events} code={code} tone="control" />
        <EventList title="Scenario · notable events" events={result.variant.events} code={code} tone="variant" />
      </div>
      <p className={s.simNote}>All figures come from the METASPATIAL simulation of a fictional network. They are simulated, not operational data.</p>
    </div>
  )
}

function KpiDelta({ label, format, better, hint, control, variant }: { label: string; format: (v: number) => string; better: Better; hint: string; control: number; variant: number }) {
  const delta = variant - control
  const worse = delta !== 0 && better !== 'neutral' && (better === 'lower' ? delta > 0 : delta < 0)
  const tone = delta === 0 || better === 'neutral' ? 'same' : worse ? 'worse' : 'better'
  const Icon = delta === 0 ? Minus : delta > 0 ? ArrowUpRight : ArrowDownRight
  const deltaText = label === 'Fill rate' ? `${delta > 0 ? '+' : ''}${(delta * 100).toFixed(1)} pts` : `${delta > 0 ? '+' : delta < 0 ? '−' : ''}${format(Math.abs(delta))}`
  return (
    <div className={s.kpi} title={hint}>
      <div className={s.kpiLabel}>{label}</div>
      <div className={s.kpiValue}>{format(variant)}</div>
      <div className={s.kpiCompare}>
        <span className={s.kpiDelta} data-tone={tone}><Icon size={13} aria-hidden />{delta === 0 ? 'No change' : better === 'neutral' ? `${deltaText} vs control` : `${deltaText} · ${worse ? 'worse' : 'better'}`}</span>
        <span className={s.kpiControl}>control {format(control)}</span>
      </div>
    </div>
  )
}

function SiteTable({ control, variant, code }: { control: SiteDay[]; variant: SiteDay[]; code: Map<string, string> }) {
  const v = useMemo(() => new Map(variant.map(x => [x.warehouseId, x])), [variant])
  return (
    <div className={s.tableWrap}>
      <table className={s.table}>
        <thead>
          <tr><th rowSpan={2}>Site</th><th colSpan={3} className={s.groupHead}><i style={{ background: SERIES.control }} />Control</th><th colSpan={3} className={s.groupHead}><i style={{ background: SERIES.variant }} />Scenario</th><th rowSpan={2}>Extra lost</th></tr>
          <tr><th>Health</th><th>Space</th><th>Lost</th><th>Health</th><th>Space</th><th>Lost</th></tr>
        </thead>
        <tbody>
          {control.map(c => {
            const x = v.get(c.warehouseId)
            const extra = (x?.lostUnits ?? 0) - c.lostUnits
            return (
              <tr key={c.warehouseId}>
                <th scope="row">{code.get(c.warehouseId) ?? '?'}</th>
                <td><Health h={c.health} /></td><td>{fmt.percent(c.utilization, 0)}</td><td>{fmt.number(c.lostUnits)}</td>
                <td>{x ? <Health h={x.health} /> : '—'}</td><td>{x ? fmt.percent(x.utilization, 0) : '—'}</td><td>{x ? fmt.number(x.lostUnits) : '—'}</td>
                <td className={cx(extra > 0 && s.worse, extra < 0 && s.better)}>{extra > 0 ? '+' : ''}{fmt.number(extra)}</td>
              </tr>
            )
          })}
        </tbody>
      </table>
    </div>
  )
}

function Health({ h }: { h: SiteDay['health'] }) {
  return <Badge tone={h === 'healthy' ? 'success' : h === 'warning' ? 'warning' : 'danger'} dot>{titleCase(h)}</Badge>
}

function EventList({ title, events, code, tone }: { title: string; events: WorldEvent[]; code: Map<string, string>; tone: 'control' | 'variant' }) {
  return (
    <Panel title={<span className={s.resultTitle}><i className={s.seriesKey} style={{ background: SERIES[tone] }} aria-hidden />{title}</span>}
      subtitle={`${events.length} warnings, stockouts and disruption changes`} flush>
      {events.length === 0 ? <p className={s.pad}>Nothing went wrong in this world.</p> : (
        <ol className={s.events}>
          {events.map((e, i) => (
            <li key={i} data-severity={e.severity}>
              <time dateTime={e.at}>{fmt.short(e.at)}</time>
              <span className={s.eventTitle}>{e.title}</span>
              {e.warehouseId && <span className={s.eventSite}>{code.get(e.warehouseId)}</span>}
            </li>
          ))}
        </ol>
      )}
    </Panel>
  )
}
