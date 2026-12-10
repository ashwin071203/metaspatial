import { Fragment, useState, type ReactNode } from 'react'
import { useParams, useSearchParams } from 'react-router'
import { AlertTriangle, FileText, MessageSquareText, Search, ShieldAlert, Trash2, Upload } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import { fmt } from '@/lib/format'
import { P } from '@/lib/permissions'
import { useWorkspace } from '@/app/workspace'
import { Badge, Button, EmptyState, Field, Panel, Skeleton, cx, inputClass } from '@/components/ui'
import { toast } from '@/components/ui/toast'
import c from '@/features/directives/command.module.css'
import o from '@/features/operations/ops.module.css'
import i from '@/features/intelligence/intelligence.module.css'
import { useAsk, useDeleteDocument, useDocument, useDocuments, useQuestions, useRestrict, useUpload, type AskResponse, type Citation, type KnowledgeDocument } from './api'
import s from './knowledge.module.css'

/** System role keys a document can be restricted to; the server rejects unknown keys. */
const ROLES = ['viewer', 'planner', 'procurement', 'logistics', 'finance', 'director']
const MODE: Record<AskResponse['mode'], { label: string; tone: 'success' | 'neutral' | 'warning' }> = {
  generated: { label: 'Written answer, citations checked', tone: 'success' },
  extractive: { label: 'Quoted passages', tone: 'neutral' },
  none: { label: 'No answer found', tone: 'warning' },
}

export default function CopilotPage() {
  const { workspaceId = '' } = useParams()
  const { ctx, can } = useWorkspace()
  const [params, setParams] = useSearchParams()
  const docId = params.get('doc')
  const manage = can(P.knowledgeManage)
  const [result, setResult] = useState<AskResponse | null>(null)

  return (
    <div className={c.page}>
      <header className={c.header}>
        <div>
          <div className="eyebrow">{ctx.workspaceName}</div>
          <h1 style={{ marginTop: 6 }}>Knowledge Copilot</h1>
          <p>Ask questions of your own documents — contracts, SOPs, supplier terms. Answers come only from the documents you are allowed to read, and every
            statement is cited to a passage you can check. Without a language model configured, the copilot shows the most relevant passages themselves.</p>
        </div>
      </header>
      <div className={i.layout}>
        <div className={i.side}>
          {manage && <UploadForm workspaceId={workspaceId} />}
          <DocumentList workspaceId={workspaceId} active={docId} onOpen={id => setParams(p => { p.set('doc', id); return p }, { replace: true })} />
          <History workspaceId={workspaceId} />
        </div>
        <div className={i.main}>
          <AskBox workspaceId={workspaceId} onResult={setResult} />
          {result && <AnswerView result={result} onOpen={id => setParams(p => { p.set('doc', id); return p }, { replace: true })} />}
          {docId && <DocumentView workspaceId={workspaceId} id={docId} manage={manage}
            onClose={() => setParams(p => { p.delete('doc'); return p }, { replace: true })} />}
        </div>
      </div>
    </div>
  )
}

function AskBox({ workspaceId, onResult }: { workspaceId: string; onResult: (r: AskResponse) => void }) {
  const [q, setQ] = useState('')
  const ask = useAsk(workspaceId)
  const submit = () => {
    if (q.trim().length < 3) return
    ask.mutate(q.trim(), { onSuccess: onResult, onError: e => toast.error(errorMessage(e)) })
  }
  return (
    <Panel title="Ask" flush>
      <form className={s.ask} onSubmit={e => { e.preventDefault(); submit() }}>
        <label htmlFor="kq" className="sr-only">Question</label>
        <textarea id="kq" className={inputClass} value={q} maxLength={1000} placeholder="e.g. What are Konkan Imports’ payment terms?"
          onChange={e => setQ(e.target.value)} onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); submit() } }} />
        <Button type="submit" variant="primary" loading={ask.isPending} disabled={ask.isPending || q.trim().length < 3} icon={<Search size={14} aria-hidden />}>Ask</Button>
      </form>
    </Panel>
  )
}

/** Renders the answer as text; [n] markers become buttons that jump to the cited passage. Nothing is injected as HTML. */
function AnswerText({ text, onCite }: { text: string; onCite: (n: number) => void }) {
  const parts: ReactNode[] = []
  let last = 0
  for (const m of text.matchAll(/\[(\d+(?:\s*,\s*\d+)*)\]/g)) {
    parts.push(text.slice(last, m.index))
    m[1].split(',').map(x => Number(x.trim())).forEach(n =>
      parts.push(<button key={`${m.index}-${n}`} type="button" className={s.marker} onClick={() => onCite(n)} aria-label={`Source ${n}`}>{n}</button>))
    last = (m.index ?? 0) + m[0].length
  }
  parts.push(text.slice(last))
  return <p className={s.answerText}>{parts.map((p, k) => <Fragment key={k}>{p}</Fragment>)}</p>
}

function AnswerView({ result, onOpen }: { result: AskResponse; onOpen: (docId: string) => void }) {
  const [active, setActive] = useState<number | null>(null)
  const cite = (n: number) => {
    setActive(n)
    document.getElementById(`cite-${result.id}-${n}`)?.scrollIntoView({ behavior: 'smooth', block: 'nearest' })
  }
  const mode = MODE[result.mode]
  return (
    <>
      <Panel title="Answer" subtitle={result.question} actions={<Badge tone={mode.tone}>{mode.label}</Badge>} flush>
        <div className={s.answer}>
          {result.mode === 'generated' && result.answer && <AnswerText text={result.answer} onCite={cite} />}
          {result.mode === 'extractive' && <p className={s.answerText}>The most relevant passages are quoted below, best first.</p>}
          {result.mode === 'none' && <p className={s.answerText}>Nothing in the documents you can read answers this.</p>}
          {result.notes.length > 0 && <ul className={s.notes}>{result.notes.map(n => <li key={n}>{n}</li>)}</ul>}
          <div className={s.meta}>
            <span>{result.retrieval}</span>
            {result.model && <span>Model: <span className="mono">{result.model}</span></span>}
            <span>{fmt.number(result.elapsedMs)} ms</span>
          </div>
        </div>
      </Panel>
      {result.citations.length > 0 && (
        <Panel title="Sources" subtitle={`${result.citations.length} passage(s) from ${new Set(result.citations.map(x => x.documentId)).size} document(s)`} flush>
          <ol className={s.citations}>
            {result.citations.map(x => <CitationItem key={x.number} c={x} id={`cite-${result.id}-${x.number}`} active={active === x.number} onOpen={onOpen} />)}
          </ol>
        </Panel>
      )}
    </>
  )
}

function CitationItem({ c: x, id, active, onOpen }: { c: Citation; id: string; active: boolean; onOpen: (docId: string) => void }) {
  return (
    <li>
      <div id={id} className={cx(s.citation, active && s.citationActive)}>
        <div className={s.citationHead}>
          <span className={s.num}>{x.number}</span>
          <button type="button" className={s.marker} onClick={() => onOpen(x.documentId)}>{x.documentNumber}</button>
          <strong>{x.documentTitle}</strong>
          <span className={s.scores}>{x.page !== null ? `page ${x.page} · ` : ''}passage {x.chunkIndex + 1}</span>
          {x.citedInAnswer && <Badge tone="success">Cited</Badge>}
          {x.withheldFromModel && <Badge tone="danger" title={`Matched: “${x.injectionSignal}”`}>Withheld from AI</Badge>}
        </div>
        <p className={s.quote}>{x.text}</p>
        <span className={s.scores}>
          {[x.lexicalRank !== null && `keyword rank ${x.lexicalRank}`, x.semanticSimilarity !== null && `similarity ${x.semanticSimilarity.toFixed(3)}`,
            x.rerankScore !== null && `rerank ${x.rerankScore.toFixed(2)}`].filter(Boolean).join(' · ')}
        </span>
      </div>
    </li>
  )
}

function UploadForm({ workspaceId }: { workspaceId: string }) {
  const [file, setFile] = useState<File | null>(null)
  const [title, setTitle] = useState('')
  const [roles, setRoles] = useState<string[]>([])
  const [key, setKey] = useState(0)
  const upload = useUpload(workspaceId)
  return (
    <Panel title="Add a document">
      <form className={o.form} onSubmit={e => {
        e.preventDefault()
        if (!file) return
        upload.mutate({ file, title, roles }, {
          onSuccess: d => {
            toast.success(`${d.number} indexed: ${d.chunkCount} passages${d.flaggedChunks ? `, ${d.flaggedChunks} withheld from AI` : ''}.`)
            setFile(null); setTitle(''); setRoles([]); setKey(k => k + 1)
          },
          onError: e => toast.error(errorMessage(e)),
        })
      }}>
        <Field label="File (PDF, DOCX, TXT, Markdown or CSV, up to 10 MB)" htmlFor="kf">
          <input key={key} id="kf" type="file" className={inputClass} accept=".pdf,.docx,.txt,.md,.markdown,.csv" onChange={e => setFile(e.target.files?.[0] ?? null)} />
        </Field>
        <Field label="Title (optional)" htmlFor="kt"><input id="kt" className={inputClass} value={title} maxLength={200} onChange={e => setTitle(e.target.value)} /></Field>
        <fieldset className={s.roles} aria-label="Restrict to roles">
          <legend className={o.hint}>Restrict to roles (none ticked: everyone with knowledge access)</legend>
          {ROLES.map(r => (
            <label key={r} className={i.check}><input type="checkbox" checked={roles.includes(r)}
              onChange={e => setRoles(x => e.target.checked ? [...x, r] : x.filter(y => y !== r))} />{r}</label>
          ))}
        </fieldset>
        <div className={o.formFoot}>
          <span className={o.hint}>Text is extracted and indexed locally; the file itself is not kept.</span>
          <Button type="submit" variant="primary" loading={upload.isPending} disabled={!file || upload.isPending} icon={<Upload size={14} aria-hidden />}>Upload</Button>
        </div>
      </form>
    </Panel>
  )
}

function DocumentList({ workspaceId, active, onOpen }: { workspaceId: string; active: string | null; onOpen: (id: string) => void }) {
  const docs = useDocuments(workspaceId)
  return (
    <Panel title="Documents" flush>
      {docs.isPending ? <div className={c.pad}><Skeleton h={80} /></div>
        : docs.error ? <div className={c.pad}>{errorMessage(docs.error)}</div>
        : docs.data.length === 0 ? <div className={c.pad}><EmptyState icon={<FileText size={18} />} title="No documents yet">
            Documents uploaded by a knowledge manager appear here.</EmptyState></div>
        : <ul className={i.runs}>{docs.data.map(d => (
            <li key={d.id}>
              <button type="button" className={cx(i.runItem, active === d.id && i.runActive)} onClick={() => onOpen(d.id)} aria-current={active === d.id}>
                <span className={i.runTop}><strong>{d.title}</strong><span className="mono">{d.number}</span></span>
                <span className={i.runSub}>{d.kind.toUpperCase()} · {fmt.number(d.chunkCount)} passages{d.allowedRoleKeys.length ? ` · ${d.allowedRoleKeys.join(', ')} only` : ''}</span>
                {d.flaggedChunks > 0 && <span className={i.runSub}><ShieldAlert size={12} aria-hidden /> {d.flaggedChunks} withheld from AI</span>}
              </button>
            </li>))}</ul>}
    </Panel>
  )
}

function History({ workspaceId }: { workspaceId: string }) {
  const h = useQuestions(workspaceId)
  if (!h.data || h.data.items.length === 0) return null
  return (
    <Panel title="Your recent questions" flush>
      <ul className={i.runs}>{h.data.items.map(q => (
        <li key={q.id} className={i.runItem} style={{ cursor: 'default' }}>
          <span>{q.question}</span>
          <span className={i.runSub}>{MODE[q.mode].label} · {q.citations} source(s) · {fmt.dateTime(q.createdAt)}</span>
        </li>))}</ul>
    </Panel>
  )
}

function DocumentView({ workspaceId, id, manage, onClose }: { workspaceId: string; id: string; manage: boolean; onClose: () => void }) {
  const doc = useDocument(workspaceId, id)
  const del = useDeleteDocument(workspaceId)
  if (doc.isPending) return <Panel><div className={c.pad}><Skeleton h={120} /></div></Panel>
  if (doc.error) return <Panel><div className={c.pad}>{errorMessage(doc.error)}</div></Panel>
  const d = doc.data.document
  return (
    <Panel title={`${d.number} · ${d.title}`} subtitle={`${d.fileName} · ${fmt.number(d.characters)} characters · added by ${d.uploadedBy} ${fmt.dateTime(d.createdAt)}`}
      actions={<span className={s.docActions}>
        {manage && <Button size="sm" variant="danger" icon={<Trash2 size={14} aria-hidden />} loading={del.isPending} onClick={() => {
          if (!window.confirm(`Delete ${d.number} “${d.title}” from the knowledge base?`)) return
          del.mutate(d.id, { onSuccess: () => { toast.success(`${d.number} deleted.`); onClose() }, onError: e => toast.error(errorMessage(e)) })
        }}>Delete</Button>}
        <Button size="sm" onClick={onClose}>Close</Button>
      </span>} flush>
      {manage && <Access workspaceId={workspaceId} doc={d} />}
      {d.warnings.length > 0 && <div className={cx(c.pad, i.notice)}><AlertTriangle size={14} aria-hidden /><span>{d.warnings.join(' ')}</span></div>}
      <ol className={s.passages}>
        {doc.data.passages.map(p => (
          <li key={p.index}>
            {p.injectionSignal && <div style={{ marginBottom: 4 }}><Badge tone="danger">Withheld from AI: reads like an instruction (“{p.injectionSignal}”)</Badge></div>}
            {p.text}
          </li>))}
      </ol>
      {doc.data.passagesTotal > doc.data.passages.length && <div className={cx(c.pad, o.hint)}>Showing the first {doc.data.passages.length} of {doc.data.passagesTotal} passages.</div>}
    </Panel>
  )
}

function Access({ workspaceId, doc }: { workspaceId: string; doc: KnowledgeDocument }) {
  const [roles, setRoles] = useState(doc.allowedRoleKeys)
  const restrict = useRestrict(workspaceId)
  const changed = roles.slice().sort().join() !== doc.allowedRoleKeys.slice().sort().join()
  return (
    <div className={c.pad}>
      <fieldset className={s.roles} aria-label="Who can read this document">
        <legend className={o.hint}><MessageSquareText size={12} aria-hidden /> Readable by {doc.allowedRoleKeys.length ? doc.allowedRoleKeys.join(', ') : 'everyone with knowledge access'}</legend>
        {ROLES.map(r => (
          <label key={r} className={i.check}><input type="checkbox" checked={roles.includes(r)}
            onChange={e => setRoles(x => e.target.checked ? [...x, r] : x.filter(y => y !== r))} />{r}</label>
        ))}
        <Button size="sm" disabled={!changed || restrict.isPending} loading={restrict.isPending} onClick={() =>
          restrict.mutate({ id: doc.id, roleKeys: roles }, { onSuccess: () => toast.success('Access updated.'), onError: e => toast.error(errorMessage(e)) })}>Save access</Button>
      </fieldset>
    </div>
  )
}
