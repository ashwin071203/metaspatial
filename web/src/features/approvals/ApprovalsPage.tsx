import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { AlertTriangle, Check, ClipboardCheck, Globe2, Inbox, Lock, PackagePlus, Truck, Undo2, X } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { useMe } from '@/lib/queries'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import type { ProposalDetail, ProposalSummary } from '@/lib/types'
import { Badge, Button, EmptyState, Panel, Segmented, Skeleton, cx } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { useTwin } from '@/features/twin/store'
import { OptionDetail, OptionsTable } from '@/features/directives/DirectiveView'
import { awaitsDecisionBy, useDecideProposal, useProposal, useProposals, useWithdrawProposal, type ProposalFilter } from './api'
import { ProposalStatusBadge } from './ProposalStatusBadge'
import { LineagePanel } from './LineagePanel'
import c from '@/features/directives/command.module.css'
import s from './approvals.module.css'

/** Who is looking, for the "needs you" marker (the server applies the same rule when they act). */
function useViewer() {
  const { ctx, can } = useWorkspace()
  const me = useMe()
  return { userId: me.data?.userId ?? '', approvalLimit: ctx.approvalLimit, canDecide: can(P.approvalsDecide) }
}

export default function ApprovalsPage() {
  const { workspaceId = '' } = useParams()
  const { ctx } = useWorkspace()
  const viewer = useViewer()
  const [params, setParams] = useSearchParams()
  const filter: ProposalFilter = params.get('show') === 'all' ? 'all' : 'pending'
  const list = useProposals(workspaceId, filter)
  const selectedId = params.get('p') ?? list.data?.[0]?.id ?? null
  const select = (id: string) => setParams(p => { p.set('p', id); return p }, { replace: true })
  const setFilter = (f: ProposalFilter) => setParams(p => { if (f === 'all') p.set('show', 'all'); else p.delete('show'); return p }, { replace: true })
  const waiting = list.data?.filter(p => awaitsDecisionBy(p, viewer)).length ?? 0

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Approvals</h1>
          <p>Options from a directive's plan, put forward for a decision. Each one goes to roles whose approval limit covers its spend; nobody can approve their own.{ctx.isSimulated
            ? ' An approval is carried out in the simulation straight away: the trucks are dispatched and the purchase orders placed.'
            : ' Plans are forecasts; an approval creates real planned shipments and open purchase orders, which people then depart in Logistics and receive in Procurement.'}</p>
        </div>
        <div className={s.limit}>
          {viewer.canDecide
            ? <><span>Your approval limit</span><strong>{fmt.inr(ctx.approvalLimit)}</strong><span className={s.limitRole}>{ctx.roleName}</span></>
            : ctx.approvalsPausedUntil
              ? <><span>{ctx.roleName}</span><strong className={s.noDecide}>Paused</strong>
                  <span className={s.limitRole}>Your password was reset by an administrator, so approving is paused until {fmt.dateTime(ctx.approvalsPausedUntil)}.</span></>
              : <><span>{ctx.roleName}</span><strong className={s.noDecide}>Can't decide</strong><span className={s.limitRole}>Read-only access to approvals</span></>}
        </div>
      </header>

      <div className={c.layout}>
        <div className={c.side}>
          <Panel title="Proposals" subtitle={filter === 'pending' ? (viewer.canDecide ? `${waiting} waiting on you` : 'Awaiting a decision') : 'Most recent 100'} flush
            actions={<Segmented label="Show" value={filter} onChange={setFilter} options={[{ value: 'pending', label: 'Awaiting' }, { value: 'all', label: 'All' }]} />}>
            {list.isPending ? <div className={c.pad}><Skeleton h={14} /><Skeleton h={14} w="70%" style={{ marginTop: 10 }} /></div>
              : list.error ? <div className={c.pad}>{errorMessage(list.error)}</div>
              : list.data.length === 0 ? <div className={c.pad} style={{ color: 'var(--muted)' }}>{filter === 'pending' ? 'Nothing is awaiting a decision.' : 'No proposals yet.'}</div>
              : (
                <ul className={c.history}>
                  {list.data.map(p => <Row key={p.id} p={p} mine={awaitsDecisionBy(p, viewer)} active={p.id === selectedId} onSelect={() => select(p.id)} />)}
                </ul>
              )}
          </Panel>
        </div>
        <div className={c.main}>
          {selectedId ? <ProposalView key={selectedId} workspaceId={workspaceId} id={selectedId} />
            : list.isPending ? <Skeleton h={420} />
            : <Panel><EmptyState icon={<Inbox size={20} />} title="No proposal selected">Proposals are made from a directive's plan on the Command page.</EmptyState></Panel>}
        </div>
      </div>
    </div>
  )
}

function Row({ p, mine, active, onSelect }: { p: ProposalSummary; mine: boolean; active: boolean; onSelect: () => void }) {
  return (
    <li>
      <button className={cx(c.historyRow, active && c.historyActive)} onClick={onSelect} aria-current={active || undefined}>
        <div className={c.historyTop}>
          <span className="mono">{p.number}</span>
          <ProposalStatusBadge status={p.status} />
        </div>
        <div className={c.historyText}>{p.title}</div>
        <div className={s.rowMeta}>
          <span className={c.historyMeta}>{p.proposedBy} · {fmt.short(p.proposedAt)}</span>
          <span className={s.rowCost}>{fmt.inr(p.totalCost)}</span>
          {mine && <span className={s.needsYou}>Needs you</span>}
        </div>
      </button>
    </li>
  )
}

function ProposalView({ workspaceId, id }: { workspaceId: string; id: string }) {
  const q = useProposal(workspaceId, id)
  const { can } = useWorkspace()
  const navigate = useNavigate()
  const showPlan = useTwin(st => st.showPlan)

  if (q.isPending) return <div style={{ display: 'grid', gap: 14 }}><Skeleton h={160} /><Skeleton h={320} /></div>
  if (q.error) return <Panel><EmptyState icon={<AlertTriangle size={20} />} title="Could not load this proposal">{errorMessage(q.error)}</EmptyState></Panel>
  const d: ProposalDetail = q.data
  const p = d.proposal
  const o = d.option

  const preview = () => {
    showPlan({
      workspaceId, kind: 'proposal', sourceId: p.id, number: p.number, headline: p.title, link: `approvals?p=${p.id}`,
      warehouseIds: [...new Set([...o.moves.flatMap(m => [m.fromWarehouseId, m.toWarehouseId]), ...o.purchases.map(x => x.warehouseId)])],
      moves: o.moves.map(m => ({ fromId: m.fromWarehouseId, toId: m.toWarehouseId, trucks: m.trucks, units: m.units })),
    })
    navigate(`/w/${workspaceId}/twin`)
  }

  return (
    <div className={c.detail}>
      <Panel
        title={<span className={c.detailTitle}><span className="mono">{p.number}</span><ProposalStatusBadge status={p.status} /></span>}
        subtitle={<>From <Link to={p.optimizationRunId ? `/w/${workspaceId}/optimization?run=${p.optimizationRunId}` : `/w/${workspaceId}/command?d=${p.directiveId}`} className="mono">{p.directiveNumber}</Link> · proposed by {p.proposedBy} {fmt.dateTime(p.proposedAt)} · planned {fmt.dateTime(d.plannedAt)}</>}
        actions={<>
          {p.status === 'Pending' && can(P.intelligenceRun) && <Button size="sm" variant="ghost" onClick={() => navigate(`/w/${workspaceId}/simulation?proposal=${p.id}`)}>Simulate risk</Button>}
          {can(P.networkRead) && <Button size="sm" icon={<Globe2 size={14} />} onClick={preview}>{p.status === 'Pending' ? 'Preview on twin' : 'Show on twin'}</Button>}
        </>}>
        <h3 className={c.headline}>{p.title}</h3>
        <p className={c.rationale}>{d.description}</p>
        {d.note && <blockquote className={c.quote}><span className={s.noteBy}>{p.proposedBy}:</span> {d.note}</blockquote>}
        <dl className={s.figures}>
          <div><dt>Committed spend</dt><dd>{fmt.inr(p.totalCost)}</dd></div>
          <div><dt>Net benefit</dt><dd className={p.netBenefit > 0 ? c.pos : p.netBenefit < 0 ? c.neg : undefined}>{fmt.inr(p.netBenefit)}</dd></div>
          <div><dt>Trucks</dt><dd>{fmt.number(o.moves.reduce((n, m) => n + m.trucks, 0))}</dd></div>
          <div><dt>Units moved / bought</dt><dd>{fmt.number(o.unitsMoved)} / {fmt.number(o.purchases.reduce((n, x) => n + x.units, 0))}</dd></div>
        </dl>
      </Panel>

      {p.status === 'Pending' ? <DecisionPanel workspaceId={workspaceId} d={d} /> : <OutcomePanel d={d} />}

      <LineagePanel workspaceId={workspaceId} proposalId={p.id} />

      <Panel title="Routing" subtitle="Roles whose approval limit covers this spend, and how many members of this workspace hold each">
        {d.routing.length === 0
          ? <div className={s.warn}><AlertTriangle size={14} aria-hidden /> No role in this organization can approve {fmt.inr(p.totalCost)}. An administrator would need to raise a limit.</div>
          : (
            <ul className={s.routes}>
              {d.routing.map(r => (
                <li key={r.roleName}><strong>{r.roleName}</strong><span>up to {fmt.inr(r.approvalLimit)}</span><span className={c.muted}>{r.members} member{r.members === 1 ? '' : 's'}</span></li>
              ))}
            </ul>
          )}
      </Panel>

      <Panel title="Competing plans" subtitle={`Every option the plan for ${p.directiveNumber} weighed, as it stood when this was proposed. Proposed here: ${p.title}.`}>
        <div className={c.plan}>
          <p className={c.rationale}>{d.planHeadline}</p>
          {d.alternatives.length > 1 && <OptionsTable options={d.alternatives} proposedKey={p.optionKey} />}
          <OptionDetail option={o} action={<Badge tone="info">Proposed</Badge>} />
        </div>
      </Panel>
    </div>
  )
}

function DecisionPanel({ workspaceId, d }: { workspaceId: string; d: ProposalDetail }) {
  const { ctx } = useWorkspace()
  const [comment, setComment] = useState('')
  const decide = useDecideProposal(workspaceId, d.proposal.id)
  const withdraw = useWithdrawProposal(workspaceId, d.proposal.id)
  const v = d.viewer
  const busy = decide.isPending || withdraw.isPending

  // mutateAsync: a decision closes the proposal and replaces this panel, which would drop per-call callbacks.
  const act = (decision: 'approve' | 'reject') => decide.mutateAsync({ decision, comment: comment.trim() || null }).then(r => {
    const st = r.proposal.status
    if (st === 'Executed') toast.success(`${r.proposal.number} approved and executed`, r.proposal.outcome ?? undefined)
    else if (st === 'Failed') toast.error(`${r.proposal.number} approved but not executed`, r.proposal.outcome ?? undefined)
    else toast.info(`${r.proposal.number} rejected`)
    setComment('')
  }, () => { /* surfaced by the global mutation error toast */ })

  return (
    <Panel title="Decision" subtitle={ctx.isSimulated ? 'Approving dispatches the trucks and places the orders in the simulation immediately' : 'Approving creates planned shipments and open purchase orders for people to carry out'}>
      {v.canDecide ? (
        <div className={s.decide}>
          <textarea className={c.textarea} style={{ minHeight: 72 }} value={comment} maxLength={1000} rows={3} aria-label="Decision comment"
            placeholder="Comment (required to reject; shown on the record)" onChange={e => setComment(e.target.value)} />
          <div className={s.decideActions}>
            <Button variant="danger" icon={<X size={14} />} disabled={!comment.trim() || busy} loading={decide.isPending && decide.variables?.decision === 'reject'}
              title={comment.trim() ? undefined : 'Say why it is rejected'} onClick={() => act('reject')}>Reject</Button>
            <Button variant="primary" icon={<Check size={14} />} disabled={busy} loading={decide.isPending && decide.variables?.decision === 'approve'}
              onClick={() => act('approve')}>Approve · {fmt.inr(d.proposal.totalCost)}</Button>
          </div>
        </div>
      ) : (
        <div className={c.locked}><Lock size={15} aria-hidden /><span>{v.cannotDecideReason}</span></div>
      )}
      {v.canWithdraw && (
        <div className={s.withdraw}>
          <span className={c.muted}>You proposed this. You can withdraw it while it awaits a decision.</span>
          <Button size="sm" variant="ghost" icon={<Undo2 size={13} />} loading={withdraw.isPending} disabled={busy}
            onClick={() => withdraw.mutateAsync().then(r => toast.info(`${r.proposal.number} withdrawn`), () => {})}>Withdraw</Button>
        </div>
      )}
    </Panel>
  )
}

function OutcomePanel({ d }: { d: ProposalDetail }) {
  const p = d.proposal
  const ex = d.execution
  return (
    <Panel title="Outcome" subtitle={p.closedAt ? `Closed ${fmt.dateTime(p.closedAt)}${d.executedAtSimulationTime ? ` · executed ${fmt.dateTime(d.executedAtSimulationTime)}` : ''}` : undefined}>
      <div className={s.outcome}>
        {p.outcome && <p className={cx(s.outcomeText, p.status === 'Failed' && s.outcomeFailed)}>{p.status === 'Executed' && <ClipboardCheck size={14} aria-hidden />}{p.outcome}</p>}
        {d.decisions.length > 0 && (
          <ul className={s.decisions}>
            {d.decisions.map(x => (
              <li key={x.decidedAt}>
                <Badge tone={x.decision === 'Approved' ? 'success' : 'danger'}>{x.decision}</Badge>
                <span><strong>{x.name}</strong> · {x.roleName} (limit {fmt.inr(x.approvalLimit)}) · {fmt.dateTime(x.decidedAt)}</span>
                {x.comment && <q>{x.comment}</q>}
              </li>
            ))}
          </ul>
        )}
        {ex && ex.shipments.length > 0 && (
          <div className={c.tableWrap}>
            <div className={s.tableTitle}><Truck size={13} aria-hidden /> Shipments created</div>
            <table className={s.table}>
              <thead><tr><th scope="col">Shipment</th><th scope="col">Route</th><th scope="col">Vehicle</th><th scope="col">Units</th><th scope="col">Departs</th><th scope="col">ETA</th></tr></thead>
              <tbody>
                {ex.shipments.map(sh => (
                  <tr key={sh.id}><td className="mono">{sh.number}</td><td className="mono">{sh.fromCode} → {sh.toCode}</td><td className="mono">{sh.vehicle}</td>
                    <td>{fmt.number(sh.units)}</td><td>{fmt.short(sh.plannedDeparture)}</td><td>{fmt.short(sh.eta)}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {ex && ex.orders.length > 0 && (
          <div className={c.tableWrap}>
            <div className={s.tableTitle}><PackagePlus size={13} aria-hidden /> Purchase orders placed</div>
            <table className={s.table}>
              <thead><tr><th scope="col">Order</th><th scope="col">Site</th><th scope="col">SKU</th><th scope="col">Units</th><th scope="col">Cost</th><th scope="col">Arrives</th></tr></thead>
              <tbody>
                {ex.orders.map(po => (
                  <tr key={po.id}><td className="mono">{po.number}</td><td className="mono">{po.warehouseCode}</td><td className="mono">{po.sku}</td>
                    <td>{fmt.number(po.units)}</td><td>{fmt.inr(po.cost)}</td><td>{fmt.short(po.expectedArrival)}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </Panel>
  )
}
