import { useEffect, useRef, useState } from 'react'
import { useParams, useSearchParams } from 'react-router'
import { AnimatePresence, motion } from 'motion/react'
import { CornerDownLeft, History, Lock, Sparkles, Wand2 } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import type { DirectiveInterpretation, DirectiveSummary } from '@/lib/types'
import { Badge, Button, EmptyState, Panel, Skeleton, Tip, cx } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import { useAiReading, useAssistantStatus, useDirectives, useInterpretation, useSubmitDirective } from './api'
import { DirectiveView, SourceTag, StatusBadge } from './DirectiveView'
import s from './command.module.css'

const EXAMPLES = [
  'Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh',
  'Prepare for a 40% demand surge on laptops across the network for the next 2 weeks',
  'Rebalance smartphone stock between the DCs for 10 days',
  'Assess stock-out risk at every site for the next 5 days',
]

export default function CommandPage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const list = useDirectives(workspaceId)
  const canSubmit = can(P.directivesSubmit)
  const selectedId = params.get('d') ?? list.data?.[0]?.id ?? null
  const select = (id: string) => setParams(p => { p.set('d', id); return p }, { replace: true })

  return (
    <div className={s.page}>
      <header className={s.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Command</h1>
          <p>Give the AI workforce an instruction in plain language. Six deterministic agents scope it, forecast demand, project stock, and cost the options; the plan is a recommendation and changes nothing on its own.{!ctx.isSimulated && ' In this workspace plans are forecasts from your recorded stock, open orders and shipments, and the last 28 days of sales.'}</p>
        </div>
        {ctx.isSimulated ? <Badge tone="live" dot>Plans use simulated data</Badge>
          : <Badge tone="info" dot>Plans are forecasts</Badge>}
      </header>

      <div className={s.layout}>
        <div className={s.side}>
          {canSubmit ? <Composer workspaceId={workspaceId} onSubmitted={select} /> : (
            <Panel title="Submitting directives">
              <div className={s.locked}><Lock size={15} aria-hidden /><span>Your role can review directives and their plans but not submit them. Submitting needs the <span className="mono">directives.submit</span> permission (directors by default).</span></div>
            </Panel>
          )}
          <Panel title="History" subtitle="Most recent first" flush actions={<History size={14} color="var(--muted)" aria-hidden />}>
            {list.isPending ? <div className={s.pad}><Skeleton h={14} /><Skeleton h={14} w="70%" style={{ marginTop: 10 }} /></div>
              : list.error ? <div className={s.pad}>{errorMessage(list.error)}</div>
              : list.data.length === 0 ? <div className={s.pad} style={{ color: 'var(--muted)' }}>No directives yet.</div>
              : (
                <ul className={s.history}>
                  {list.data.map(d => <HistoryRow key={d.id} d={d} active={d.id === selectedId} onSelect={() => select(d.id)} />)}
                </ul>
              )}
          </Panel>
        </div>

        <div className={s.main}>
          {selectedId ? <DirectiveView workspaceId={workspaceId} id={selectedId} onRerun={select} />
            : list.isPending ? <Skeleton h={420} />
            : <Panel><EmptyState icon={<Sparkles size={20} />} title="No directive selected">{canSubmit ? 'Write a directive to see how the workforce plans it.' : 'Directives submitted in this workspace will appear here.'}</EmptyState></Panel>}
        </div>
      </div>
    </div>
  )
}

function HistoryRow({ d, active, onSelect }: { d: DirectiveSummary; active: boolean; onSelect: () => void }) {
  return (
    <li>
      <button className={cx(s.historyRow, active && s.historyActive)} onClick={onSelect} aria-current={active || undefined}>
        <div className={s.historyTop}>
          <span className="mono">{d.number}</span>
          <StatusBadge status={d.status} done={d.tasksDone} total={d.tasksTotal} />
        </div>
        <div className={s.historyText}>{d.text}</div>
        <div className={s.historyMeta}>{d.submittedBy} · {fmt.short(d.submittedAt)}</div>
      </button>
    </li>
  )
}

function Composer({ workspaceId, onSubmitted }: { workspaceId: string; onSubmitted: (id: string) => void }) {
  const [text, setText] = useState('')
  // An AI reading belongs to the exact text it was made for; editing the text returns to the live built-in preview.
  const [ai, setAi] = useState<{ text: string; data: DirectiveInterpretation } | null>(null)
  const ref = useRef<HTMLTextAreaElement>(null)
  const interpretation = useInterpretation(workspaceId, text, true)
  const assistant = useAssistantStatus(workspaceId)
  const aiRead = useAiReading(workspaceId)
  const submit = useSubmitDirective(workspaceId)
  const trimmed = text.trim()
  const aiData = ai && ai.text === trimmed ? ai.data : undefined
  const data = trimmed ? aiData ?? interpretation.data : undefined
  const ready = aiData ? aiData.isActionable : !!data?.isActionable && interpretation.settled && !interpretation.isFetching
  const aiEnabled = !!assistant.data?.enabled

  const send = () => {
    if (!ready || aiRead.isPending) return
    submit.mutate({ text: trimmed, useAi: aiData?.source === 'ai' }, { onSuccess: d => { setText(''); setAi(null); onSubmitted(d.directive.id) } })
  }
  const readWithAi = () => {
    if (!trimmed) return
    aiRead.mutate(trimmed, {
      onSuccess: d => setAi({ text: trimmed, data: d }),
      onError: e => toast.error(errorMessage(e)),
    })
  }

  useEffect(() => { ref.current?.focus() }, [])

  return (
    <Panel title="New directive" subtitle="Name the goal, places, products, time frame and budget">
      <div className={s.composer}>
        <textarea ref={ref} className={s.textarea} value={text} maxLength={500} rows={4} aria-label="Directive"
          placeholder="e.g. Prevent TV stock-outs in Coimbatore over the next 7 days within ₹5 lakh"
          onChange={e => setText(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter' && (e.metaKey || e.ctrlKey)) { e.preventDefault(); send() } }} />
        <Understanding text={text} data={data} fromAiButton={!!aiData} reading={aiRead.isPending}
          pending={!!trimmed && (!interpretation.settled || interpretation.isFetching) && !data} error={aiData ? null : interpretation.error} />
        <div className={s.composerFoot}>
          <span className={s.count}>{text.length}/500</span>
          <div className={s.composerActions}>
            {aiEnabled && (
              <Tip content={`Have ${assistant.data?.model ?? 'the AI model'} read the wording. Its answer is checked against this workspace before use, and it changes nothing on its own.`}>
                <Button icon={<Sparkles size={14} />} onClick={readWithAi} disabled={!trimmed || !!aiData} loading={aiRead.isPending}>
                  {aiData ? 'Read by AI' : 'Read with AI'}
                </Button>
              </Tip>
            )}
            <Button variant="primary" icon={<CornerDownLeft size={14} />} onClick={send} disabled={!ready || aiRead.isPending} loading={submit.isPending}
              title={ready ? 'Submit (Ctrl+Enter)' : undefined}>Send to workforce</Button>
          </div>
        </div>
        {assistant.data && !aiEnabled && (
          <p className={s.aiOff}>AI reading is off: this server has no Anthropic API key, so directives are read by the built-in parser.</p>
        )}
        {!text && (
          <div className={s.examples}>
            <span className={s.examplesLabel}><Wand2 size={12} aria-hidden /> Try</span>
            {EXAMPLES.map(e => <button key={e} className={s.example} onClick={() => { setText(e); ref.current?.focus() }}>{e}</button>)}
          </div>
        )}
      </div>
    </Panel>
  )
}

const TOKEN_ORDER = ['intent', 'site', 'category', 'sku', 'horizon', 'budget', 'surge', 'urgency'] as const

function Understanding({ text, data, pending, error, fromAiButton, reading }: {
  text: string; data?: DirectiveInterpretation; pending: boolean; error: unknown; fromAiButton: boolean; reading: boolean
}) {
  if (!text.trim()) return null
  if (reading) return <div className={s.understanding}><span className={s.aiReading}><Sparkles size={13} aria-hidden /> Reading with AI…</span><Skeleton h={22} w="60%" /></div>
  if (error) return <div className={s.problem}>{errorMessage(error)}</div>
  if (pending || !data) return <div className={s.understanding}><Skeleton h={22} w="60%" /></div>
  const tokens = [...data.tokens].sort((a, b) => TOKEN_ORDER.indexOf(a.kind) - TOKEN_ORDER.indexOf(b.kind))
  return (
    <div className={s.understanding} aria-live="polite">
      <SourceTag i={data} />
      <AnimatePresence initial={false}>
        <motion.div className={s.chips} layout>
          {tokens.map(t => (
            <motion.span key={`${t.kind}-${t.label}`} layout initial={{ opacity: 0, scale: 0.9 }} animate={{ opacity: 1, scale: 1 }} className={cx(s.chip, s[`chip-${t.kind}`])}
              title={`“${t.text}”`}>
              <span className={s.chipKind}>{t.kind}</span><span>{t.label}</span>
            </motion.span>
          ))}
        </motion.div>
      </AnimatePresence>
      {data.isActionable ? <p className={s.restatement}>{data.restatement}</p> : <p className={s.problem}>{data.problem}</p>}
      {(data.isActionable || fromAiButton) && data.notes.length > 0 && <ul className={s.notes}>{data.notes.map(n => <li key={n}>{n}</li>)}</ul>}
    </div>
  )
}
