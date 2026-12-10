import { Fragment, useState } from 'react'
import { useParams, useSearchParams } from 'react-router'
import { ChevronDown, ChevronLeft, ChevronRight, ChevronUp, ScrollText } from 'lucide-react'
import { useAudit } from '@/lib/queries'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { Badge, Button, EmptyState, Skeleton, cx, type Tone } from '@/components/ui'
import t from '@/components/table/table.module.css'
import s from './admin.module.css'

const OUTCOMES = [['', 'All'], ['Success', 'Success'], ['Denied', 'Denied'], ['Failed', 'Failed']] as const
const tone: Record<string, Tone> = { Success: 'success', Denied: 'danger', Failed: 'warning' }
const pretty = (json: string | null) => { if (!json) return '—'; try { return JSON.stringify(JSON.parse(json), null, 2) } catch { return json } }

export default function AuditPage() {
  const { workspaceId = '' } = useParams()
  const [params, setParams] = useSearchParams()
  const q = { outcome: params.get('outcome') ?? '', page: params.get('page') ?? '1', pageSize: '30' }
  const { data, isPending, isFetching, error } = useAudit(workspaceId, q)
  const [open, setOpen] = useState<string | null>(null)
  const page = Number(q.page)
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1

  return (
    <div className={t.page}>
      <header className={t.header}>
        <div>
          <div className="eyebrow">Govern</div>
          <h1 style={{ marginTop: 6 }}>Audit trail</h1>
          <p>Immutable record of security decisions and administrative changes in this workspace, with actor, time and before/after values.</p>
        </div>
      </header>
      <div className={t.chips} role="group" aria-label="Filter by outcome">
        {OUTCOMES.map(([v, l]) => (
          <button key={v} className={cx(t.chip, q.outcome === v && t.chipOn)} aria-pressed={q.outcome === v}
            onClick={() => setParams(v ? { outcome: v } : {}, { replace: true })}>{l}</button>
        ))}
      </div>
      {error ? <EmptyState title="Could not load the audit trail">{errorMessage(error)}</EmptyState> : (
        <div className={t.wrap}>
          {isFetching && !isPending && <div className={t.fetching} />}
          <table className={t.table}>
            <thead><tr><th>Time (IST)</th><th>Actor</th><th>Action</th><th>Resource</th><th>Outcome</th><th>Detail</th><th /></tr></thead>
            <tbody>
              {isPending ? Array.from({ length: 8 }).map((_, i) => <tr key={i}><td colSpan={7}><Skeleton h={14} /></td></tr>) : data!.items.map(a => (
                <Fragment key={a.id}>
                  <tr>
                    <td className="mono">{fmt.short(a.occurredAt)}</td>
                    <td>{a.actorName}</td>
                    <td className="mono">{a.action}</td>
                    <td><span className="muted">{a.resourceType}</span> <span className="mono">{a.resourceId?.slice(0, 40)}</span></td>
                    <td><Badge tone={tone[a.outcome]} dot>{a.outcome}</Badge></td>
                    <td className="muted" style={{ whiteSpace: 'normal', maxWidth: 360 }}>{a.detail ?? '—'}</td>
                    <td>{(a.before || a.after) && (
                      <button className={s.expand} aria-expanded={open === a.id} aria-label="Show before and after values" onClick={() => setOpen(open === a.id ? null : a.id)}>
                        {open === a.id ? <ChevronUp size={15} /> : <ChevronDown size={15} />}
                      </button>)}
                    </td>
                  </tr>
                  {open === a.id && (
                    <tr><td colSpan={7} style={{ padding: 0 }}>
                      <div className={s.diff}>
                        <div><div className="eyebrow" style={{ marginBottom: 6 }}>Before</div><pre>{pretty(a.before)}</pre></div>
                        <div><div className="eyebrow" style={{ marginBottom: 6 }}>After</div><pre>{pretty(a.after)}</pre></div>
                      </div>
                    </td></tr>
                  )}
                </Fragment>
              ))}
            </tbody>
          </table>
          {data?.items.length === 0 && <EmptyState icon={<ScrollText size={20} />} title="No audit events match">Events appear here as people act in the workspace.</EmptyState>}
        </div>
      )}
      {data && data.total > data.pageSize && (
        <div className={t.pager}>
          <span>Page {page} of {pages} · {fmt.number(data.total)} events</span>
          <div className={t.pagerBtns}>
            <Button size="sm" iconOnly icon={<ChevronLeft size={14} />} disabled={page <= 1} aria-label="Previous page" onClick={() => setParams({ ...(q.outcome && { outcome: q.outcome }), page: String(page - 1) })} />
            <Button size="sm" iconOnly icon={<ChevronRight size={14} />} disabled={page >= pages} aria-label="Next page" onClick={() => setParams({ ...(q.outcome && { outcome: q.outcome }), page: String(page + 1) })} />
          </div>
        </div>
      )}
    </div>
  )
}
