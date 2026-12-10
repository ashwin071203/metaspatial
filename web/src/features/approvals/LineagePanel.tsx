import { useQuery } from '@tanstack/react-query'
import { CheckCircle2, CircleDashed, CircleMinus, XCircle } from 'lucide-react'
import { api, errorMessage, ws } from '@/lib/api'
import { fmt } from '@/lib/format'
import { Panel, Skeleton } from '@/components/ui'
import s from './lineage.module.css'

interface LineageStep { stage: string; status: 'done' | 'pending' | 'skipped' | 'failed'; title: string; detail: string; reference: string | null; referenceId: string | null; at: string | null }
interface DecisionLineage { proposalId: string; proposalNumber: string; title: string; source: string; status: string; steps: LineageStep[]; models: string[] }

const ICON = { done: CheckCircle2, pending: CircleDashed, skipped: CircleMinus, failed: XCircle }
const LABEL = { done: 'Done', pending: 'Pending', skipped: 'Skipped', failed: 'Failed' }

/** Why this plan exists and what has happened to it: Predict → Optimize → Simulate → Explain → Validate → Approve → Execute. */
export function LineagePanel({ workspaceId, proposalId }: { workspaceId: string; proposalId: string }) {
  const q = useQuery({
    queryKey: ['ws', workspaceId, 'proposals', 'detail', proposalId, 'lineage'],
    queryFn: () => api<DecisionLineage>(ws(workspaceId, `/proposals/${proposalId}/lineage`)),
  })
  return (
    <Panel title="Decision lineage" subtitle="How this plan was produced and checked, from the stored records">
      {q.isPending ? <Skeleton h={120} /> : q.error ? <span>{errorMessage(q.error)}</span> : (
        <>
          <ol className={s.steps}>
            {q.data.steps.map((st, k) => {
              const Icon = ICON[st.status]
              return (
                <li key={k} className={s.step}>
                  <span className={s.stage}>{st.stage}</span>
                  <Icon size={16} className={`${s.icon} ${s[st.status]}`} aria-label={LABEL[st.status]} />
                  <span className={s.body}>
                    <span className={s.title}>{st.title}</span>
                    {st.detail && <span className={s.detail}>{st.detail}</span>}
                    {st.at && <span className={s.when}>{fmt.dateTime(st.at)}</span>}
                  </span>
                </li>
              )
            })}
          </ol>
          {q.data.models.length > 0 && <p className={s.models}>Models: {q.data.models.join(' · ')}</p>}
        </>
      )}
    </Panel>
  )
}
