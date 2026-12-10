import { Link, useParams } from 'react-router'
import { Info } from 'lucide-react'
import type { Kpi } from '@/lib/types'
import { fmt } from '@/lib/format'
import { AnimatedNumber, Skeleton, Tip } from '@/components/ui'
import s from './overview.module.css'

const toneColor = { positive: 'var(--success)', warning: 'var(--warning)', critical: 'var(--danger)', neutral: 'var(--accent-300)' }

export function KpiTile({ kpi, compact }: { kpi: Kpi; compact?: boolean }) {
  const { workspaceId } = useParams()
  const body = (
    <>
      <div className={s.kpiHead}>
        <span className={s.kpiLabel}>{kpi.label}</span>
        <Tip content={<><strong style={{ color: 'var(--text)' }}>How it's calculated</strong><div className="mono" style={{ margin: '6px 0' }}>{kpi.formula}</div>{kpi.explanation}</>}>
          <button className={s.kpiInfo} aria-label={`How ${kpi.label} is calculated`} onClick={e => e.preventDefault()}><Info size={13} /></button>
        </Tip>
      </div>
      <div className={compact ? s.kpiValueSm : s.kpiValue}>
        <span className={s.tone} style={{ background: toneColor[kpi.tone] }} aria-hidden />
        <AnimatedNumber value={kpi.value} format={v => fmt.kpi(v, kpi.format)} />
      </div>
    </>
  )
  return kpi.link
    ? <Link to={`/w/${workspaceId}${kpi.link}`} className={compact ? s.kpiCompact : s.kpi}>{body}</Link>
    : <div className={compact ? s.kpiCompact : s.kpi}>{body}</div>
}

export function KpiStrip({ kpis, loading }: { kpis?: Kpi[]; loading?: boolean }) {
  if (loading || !kpis) return <div className={s.strip}>{Array.from({ length: 6 }).map((_, i) => <Skeleton key={i} h={58} />)}</div>
  return <div className={s.strip}>{kpis.map(k => <KpiTile key={k.key} kpi={k} compact />)}</div>
}
