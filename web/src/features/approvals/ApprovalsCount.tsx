import { useMe } from '@/lib/queries'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import { awaitsDecisionBy, useProposals } from './api'

/** How many pending proposals this member could decide; nothing for members who cannot decide. */
export function ApprovalsCount({ className }: { className?: string }) {
  const { ctx, can } = useWorkspace()
  const me = useMe()
  const canDecide = can(P.approvalsDecide)
  const q = useProposals(ctx.workspaceId, 'pending', canDecide && can(P.agentsRead))
  const viewer = { userId: me.data?.userId ?? '', approvalLimit: ctx.approvalLimit, canDecide }
  const n = q.data?.filter(p => awaitsDecisionBy(p, viewer)).length ?? 0
  if (!n) return null
  return <span className={className} aria-label={`${n} awaiting your decision`} title={`${n} awaiting your decision`}>{n}</span>
}
