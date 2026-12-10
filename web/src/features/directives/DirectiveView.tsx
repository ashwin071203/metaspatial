import { useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { motion } from 'motion/react'
import { AlertTriangle, Check, ChevronDown, ClipboardList, Clock3, Globe2, Loader2, MinusCircle, RotateCw, Send, Sparkles, XCircle } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import type { AgentTask, DirectiveDetail, DirectiveInterpretation, DirectiveStatus, Plan, PlanOption } from '@/lib/types'
import { Badge, Button, EmptyState, Panel, Skeleton, Tip, cx, type Tone } from '@/components/ui'
import { useTwin } from '@/features/twin/store'
import { toast } from '@/components/ui/toast'
import { useCreateProposal, useDirectiveProposals } from '@/features/approvals/api'
import { ProposalStatusBadge } from '@/features/approvals/ProposalStatusBadge'
import { useDirective, useSubmitDirective } from './api'
import { AgentOutput } from './AgentOutput'
import { RiskTable } from './RiskTable'
import s from './command.module.css'

const statusTone: Record<DirectiveStatus, Tone> = { Queued: 'neutral', Running: 'live', Completed: 'success', Failed: 'danger' }

export function StatusBadge({ status, done, total }: { status: DirectiveStatus; done: number; total: number }) {
  return <Badge tone={statusTone[status]} dot pulse={status === 'Running'}>{status === 'Running' ? `Running ${done}/${total}` : status}</Badge>
}

/** Says who read the directive: the AI model (checked against the workspace) or the built-in parser. */
export function SourceTag({ i }: { i: DirectiveInterpretation }) {
  return i.source === 'ai'
    ? <span className={s.source}><Badge tone="info" title="Read by an AI model, then checked against this workspace's sites, products and limits"><Sparkles size={11} aria-hidden /> AI reading</Badge>{i.model && <span className={s.sourceModel}>{i.model}</span>}</span>
    : <span className={s.source}><Badge title="Read by the built-in rule-based parser">Built-in reading</Badge></span>
}

export function DirectiveView({ workspaceId, id, onRerun }: { workspaceId: string; id: string; onRerun: (id: string) => void }) {
  const q = useDirective(workspaceId, id)
  const { can, ctx } = useWorkspace()
  const rerun = useSubmitDirective(workspaceId)
  const navigate = useNavigate()
  const showPlan = useTwin(st => st.showPlan)

  if (q.isPending) return <div style={{ display: 'grid', gap: 14 }}><Skeleton h={120} /><Skeleton h={320} /></div>
  if (q.error) return <Panel><EmptyState icon={<AlertTriangle size={20} />} title="Could not load this directive">{errorMessage(q.error)}</EmptyState></Panel>
  const d: DirectiveDetail = q.data
  const plan = d.plan
  const recommended = plan?.options.find(o => o.recommended) ?? null

  const openOnTwin = () => {
    if (!plan) return
    showPlan({
      workspaceId, kind: 'recommendation', sourceId: d.directive.id, link: `command?d=${d.directive.id}`, number: d.directive.number, headline: plan.headline,
      warehouseIds: plan.affectedWarehouseIds,
      moves: (recommended?.moves ?? []).map(m => ({ fromId: m.fromWarehouseId, toId: m.toWarehouseId, trucks: m.trucks, units: m.units })),
    })
    navigate(`/w/${workspaceId}/twin`)
  }

  return (
    <div className={s.detail}>
      <Panel
        title={<span className={s.detailTitle}><span className="mono">{d.directive.number}</span><StatusBadge status={d.directive.status} done={d.directive.tasksDone} total={d.directive.tasksTotal} /></span>}
        subtitle={`${d.directive.submittedBy} · submitted ${fmt.dateTime(d.directive.submittedAt)} · planned ${ctx.isSimulated ? 'at simulated ' : ''}${fmt.dateTime(d.directive.simulationTime)}`}
        actions={
          <div className={s.actions}>
            {plan && can(P.networkRead) && <Button size="sm" icon={<Globe2 size={14} />} onClick={openOnTwin}>Show on twin</Button>}
            {can(P.directivesSubmit) && d.directive.status !== 'Queued' && d.directive.status !== 'Running' && (
              <Tip content="Submit the same text again against the network as it is now">
                <Button size="sm" icon={<RotateCw size={14} />} loading={rerun.isPending}
                  onClick={() => rerun.mutate({ text: d.directive.text, useAi: d.interpretation.source === 'ai' }, { onSuccess: r => onRerun(r.directive.id) })}>Run again</Button>
              </Tip>
            )}
          </div>
        }>
        <blockquote className={s.quote}>{d.directive.text}</blockquote>
        <div className={s.chips} style={{ marginTop: 10 }}>
          {d.interpretation.tokens.map(t => <span key={`${t.kind}-${t.label}`} className={cx(s.chip, s[`chip-${t.kind}`])}><span className={s.chipKind}>{t.kind}</span><span>{t.label}</span></span>)}
        </div>
        <p className={s.restatement}>{d.interpretation.restatement}</p>
        <div style={{ marginTop: 8 }}><SourceTag i={d.interpretation} /></div>
      </Panel>

      {plan ? <PlanPanel plan={plan} workspaceId={workspaceId} directiveId={d.directive.id} /> : d.directive.status === 'Failed' ? (
        <Panel><div className={s.failed}><XCircle size={16} aria-hidden /><div><strong>No plan was produced.</strong><p>{d.directive.error}</p></div></div></Panel>
      ) : null}

      <Panel title="Workforce run" subtitle="Each step, the agent that ran it, its time budget and attempts, and what it found" flush>
        <Pipeline tasks={d.tasks} />
        <ol className={s.timeline}>
          {d.tasks.map(t => <TaskRow key={t.id} task={t} />)}
        </ol>
      </Panel>
    </div>
  )
}

const taskIcon = (t: AgentTask) => {
  switch (t.status) {
    case 'Succeeded': return <Check size={13} />
    case 'Running': return <Loader2 size={13} className={s.spin} />
    case 'Failed': return <XCircle size={13} />
    case 'Skipped': return <MinusCircle size={13} />
    default: return <Clock3 size={13} />
  }
}

/** Compact graph: one node per task in run order, with every dependency drawn as an edge. */
function Pipeline({ tasks }: { tasks: AgentTask[] }) {
  const W = 112, gap = 20, H = 54, y = 34
  const x = (i: number) => 12 + i * (W + gap)
  const index = new Map(tasks.map((t, i) => [t.key, i]))
  const width = x(tasks.length - 1) + W + 12
  return (
    <div className={s.pipelineWrap}>
      <svg className={s.pipeline} viewBox={`0 0 ${width} ${y + H + 10}`} style={{ minWidth: Math.min(width, 640) }} role="img" aria-label="Task graph">
        {tasks.flatMap(t => t.dependsOn.map(dep => {
          const from = index.get(dep), to = index.get(t.key)
          if (from === undefined || to === undefined) return null
          const x1 = x(from) + W, x2 = x(to), adjacent = to - from === 1
          const d = adjacent ? `M${x1},${y + H / 2} L${x2},${y + H / 2}` : `M${x(from) + W / 2},${y} C${x(from) + W / 2},${y - 26} ${x(to) + W / 2},${y - 26} ${x(to) + W / 2},${y}`
          return <path key={`${dep}-${t.key}`} d={d} className={s.edge} markerEnd="url(#dag-arrow)" />
        }))}
        <defs>
          <marker id="dag-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse"><path d="M0,0 L10,5 L0,10 z" fill="var(--border-strong)" /></marker>
        </defs>
        {tasks.map((t, i) => (
          <g key={t.id} transform={`translate(${x(i)},${y})`} className={cx(s.node, s[`node-${t.status}`])}>
            <rect width={W} height={H} rx={8} />
            <text x={10} y={20} className={s.nodeAgent}>{t.agent}</text>
            <text x={10} y={38} className={s.nodeTitle}>{t.title.length > 18 ? `${t.title.slice(0, 17)}…` : t.title}</text>
            <circle cx={W - 12} cy={14} r={4} className={s.nodeDot} />
          </g>
        ))}
      </svg>
    </div>
  )
}

function TaskRow({ task: t }: { task: AgentTask }) {
  const [open, setOpen] = useState(false)
  const hasOutput = t.output !== null && t.output !== undefined && t.status === 'Succeeded'
  return (
    <li className={cx(s.task, s[`task-${t.status}`])}>
      <span className={s.taskIcon} aria-hidden>{taskIcon(t)}</span>
      <div className={s.taskBody}>
        <div className={s.taskHead}>
          <strong>{t.title}</strong>
          <span className={s.agent}>{t.agent} agent</span>
          <span className={s.taskMeta}>
            {t.durationMs !== null && <span title="Wall-clock time of the last attempt">{t.durationMs} ms</span>}
            {t.attempts > 0 && <span title={`Up to ${t.maxAttempts} attempts`}>attempt {t.attempts}/{t.maxAttempts}</span>}
            <span title="Time budget per attempt">budget {t.budgetMs / 1000}s</span>
          </span>
        </div>
        {t.summary && <p className={s.taskSummary}>{t.summary}</p>}
        {t.error && <p className={s.taskError}>{t.status === 'Pending' ? `Attempt failed, retrying: ${t.error}` : t.error}</p>}
        {t.dependsOn.length > 0 && <div className={s.deps}>after {t.dependsOn.join(', ')}</div>}
        {hasOutput && t.key !== 'plan' && (
          <>
            <button className={s.disclose} aria-expanded={open} onClick={() => setOpen(o => !o)}>
              <ChevronDown size={13} style={{ transform: open ? 'rotate(180deg)' : undefined, transition: 'transform var(--dur-1)' }} /> {open ? 'Hide' : 'Show'} output
            </button>
            {open && <motion.div initial={{ opacity: 0, y: -4 }} animate={{ opacity: 1, y: 0 }}><AgentOutput taskKey={t.key} output={t.output} /></motion.div>}
          </>
        )}
      </div>
    </li>
  )
}

function PlanPanel({ plan, workspaceId, directiveId }: { plan: Plan; workspaceId: string; directiveId: string }) {
  const { can, ctx } = useWorkspace()
  const canPropose = can(P.inventoryPropose)
  const proposals = useDirectiveProposals(workspaceId, directiveId)
  const pendingFor = (key: string) => proposals.data?.find(p => p.optionKey === key && p.status === 'Pending')
  const executed = proposals.data?.find(p => p.status === 'Executed')

  const action = (o: PlanOption) => {
    const pending = pendingFor(o.key)
    if (pending) return <Link className={s.pendingLink} to={`/w/${workspaceId}/approvals?p=${pending.id}`}><span className="mono">{pending.number}</span> awaiting decision</Link>
    if (!canPropose || executed) return null
    return <ProposeButton workspaceId={workspaceId} directiveId={directiveId} option={o} />
  }

  return (
    <Panel title={<span className={s.detailTitle}><Sparkles size={15} color="var(--highlight-500)" aria-hidden />Recommendation</span>}
      subtitle={`${ctx.isSimulated ? 'Computed from simulated data.' : 'A forecast from recorded data.'} Nothing changes until an option is proposed and approved by someone with a high enough approval limit.`}>
      <div className={s.plan}>
        <h3 className={s.headline}>{plan.headline}</h3>
        <p className={s.rationale}>{plan.rationale}</p>
        {plan.options.length > 1 && <OptionsTable options={plan.options} />}
        {plan.options.filter(o => o.moves.length || o.purchases.length).map(o => <OptionDetail key={o.key} option={o} action={action(o)} />)}
        {proposals.data && proposals.data.length > 0 && (
          <div className={s.proposalList}>
            <div className={s.proposalListHead}><ClipboardList size={13} aria-hidden /> Proposals from this plan</div>
            <ul>
              {proposals.data.map(p => (
                <li key={p.id}>
                  <Link to={`/w/${workspaceId}/approvals?p=${p.id}`}><span className="mono">{p.number}</span> {p.title}</Link>
                  <span className={s.muted}>{p.proposedBy} · {fmt.inr(p.totalCost)}</span>
                  <ProposalStatusBadge status={p.status} />
                </li>
              ))}
            </ul>
          </div>
        )}
        {plan.risks.length > 0 && <RiskTable risks={plan.risks} />}
        <details className={s.assumptions}>
          <summary>Assumptions and method</summary>
          <ul>{plan.assumptions.map(a => <li key={a}>{a}</li>)}</ul>
        </details>
      </div>
    </Panel>
  )
}

/** Puts one option forward for approval, with an optional note for the approver. */
function ProposeButton({ workspaceId, directiveId, option }: { workspaceId: string; directiveId: string; option: PlanOption }) {
  const [open, setOpen] = useState(false)
  const [note, setNote] = useState('')
  const create = useCreateProposal(workspaceId, directiveId)
  const navigate = useNavigate()
  if (!open) return <Button size="sm" icon={<Send size={13} />} onClick={() => setOpen(true)}>Propose</Button>
  return (
    <div className={s.proposeForm}>
      <textarea className={s.textarea} style={{ minHeight: 64 }} value={note} maxLength={1000} rows={2} autoFocus aria-label={`Note to the approver for ${option.title}`}
        placeholder="Why this option? (optional, shown to the approver)" onChange={e => setNote(e.target.value)} />
      <div className={s.actions}>
        <Button size="sm" variant="ghost" onClick={() => { setOpen(false); setNote('') }}>Cancel</Button>
        <Button size="sm" variant="primary" icon={<Send size={13} />} loading={create.isPending}
          // mutateAsync: the list refresh replaces this button with a "pending" link, and per-call callbacks would be dropped on unmount.
          onClick={() => create.mutateAsync({ optionKey: option.key, note: note.trim() || null }).then(d => {
            toast.success(`${d.proposal.number} sent for approval`, `${fmt.inr(d.proposal.totalCost)} · routed to ${d.routing.map(r => r.roleName).join(', ') || 'no role with a high enough limit'}`)
            navigate(`/w/${workspaceId}/approvals?p=${d.proposal.id}`)
          }, () => { /* surfaced by the global mutation error toast */ })}>Send for approval · {fmt.inr(option.totalCost)}</Button>
      </div>
    </div>
  )
}

/** Side-by-side comparison of a plan's options; `proposedKey` marks the one put forward for approval. */
export function OptionsTable({ options, proposedKey }: { options: PlanOption[]; proposedKey?: string }) {
  const rows: { label: string; hint?: string; value: (o: PlanOption) => React.ReactNode }[] = [
    { label: 'Committed spend', hint: 'Transport plus purchase value', value: o => fmt.inr(o.totalCost) },
    { label: 'Transport', value: o => fmt.inr(o.transportCost) },
    { label: 'Purchases', value: o => fmt.inr(o.purchaseCost) },
    { label: 'Units moved', value: o => fmt.number(o.unitsMoved) },
    { label: 'Demand lost (in scope)', value: o => fmt.number(o.lostUnits) },
    { label: 'Margin lost (in scope)', value: o => fmt.inr(o.lostMargin) },
    { label: 'Margin protected', hint: 'Network-wide, against keeping the current schedule', value: o => fmt.inr(o.marginProtected) },
    { label: 'Net benefit', hint: 'Margin protected − transport − supplier premium', value: o => <span className={o.netBenefit > 0 ? s.pos : o.netBenefit < 0 ? s.neg : undefined}>{fmt.inr(o.netBenefit)}</span> },
    { label: 'Within budget', value: o => (o.withinBudget ? 'Yes' : <span className={s.neg}>No</span>) },
  ]
  return (
    <div className={s.tableWrap}>
      <table className={s.options}>
        <thead>
          <tr>
            <th scope="col"><span className="sr-only">Measure</span></th>
            {options.map(o => (
              <th key={o.key} scope="col" className={cx(o.recommended && s.recCol, o.key === proposedKey && s.propCol)}>
                {o.key === proposedKey && <span className={s.propTag}>Proposed</span>}
                {o.recommended && <span className={s.recTag}>Recommended</span>}
                <span>{o.title}</span>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map(r => (
            <tr key={r.label}>
              <th scope="row" title={r.hint}>{r.label}</th>
              {options.map(o => <td key={o.key} className={cx(o.recommended && s.recCol, o.key === proposedKey && s.propCol)}>{r.value(o)}</td>)}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

export function OptionDetail({ option: o, action }: { option: PlanOption; action?: React.ReactNode }) {
  return (
    <div className={cx(s.optionCard, o.recommended && s.optionRec)}>
      <div className={s.optionHead}><strong>{o.title}</strong>{o.recommended && <Badge tone="warning">Recommended</Badge>}{action && <span className={s.optionAction}>{action}</span>}</div>
      <p className={s.optionDesc}>{o.description}</p>
      {o.moves.length > 0 && (
        <ul className={s.moves}>
          {o.moves.map(m => (
            <li key={`${m.fromCode}-${m.toCode}`}>
              <span className={s.route}><span className="mono">{m.fromCode}</span> → <span className="mono">{m.toCode}</span></span>
              <span>{m.trucks} truck{m.trucks === 1 ? '' : 's'} · {fmt.number(m.units)} units · {fmt.m3(m.volumeM3)}</span>
              <span className={s.muted}>departs {fmt.short(m.departure)} · arrives {fmt.short(m.eta)} · {fmt.inr(m.cost)}</span>
              <span className={s.lines}>{m.lines.map(l => `${l.sku} ×${fmt.number(l.units)}`).join(' · ')}</span>
            </li>
          ))}
        </ul>
      )}
      {o.purchases.length > 0 && (
        <ul className={s.moves}>
          {o.purchases.map(p => (
            <li key={`${p.warehouseCode}-${p.sku}`}>
              <span className={s.route}>{p.supplierCode ? <>Buy from <span className="mono">{p.supplierCode}</span></> : 'Spot buy'} → <span className="mono">{p.warehouseCode}</span></span>
              <span>{p.sku} ×{fmt.number(p.units)}</span>
              <span className={s.muted}>arrives {fmt.short(p.expectedArrival)} · {fmt.inr(p.cost)}</span>
            </li>
          ))}
        </ul>
      )}
      {o.caveats.length > 0 && <ul className={s.caveats}>{o.caveats.map(c => <li key={c}><AlertTriangle size={12} aria-hidden />{c}</li>)}</ul>}
    </div>
  )
}
