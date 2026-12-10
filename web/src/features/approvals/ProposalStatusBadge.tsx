import type { ProposalStatus } from '@/lib/types'
import { Badge, type Tone } from '@/components/ui'

const tone: Record<ProposalStatus, Tone> = {
  Pending: 'warning', Executed: 'success', Failed: 'danger', Rejected: 'danger', Withdrawn: 'neutral', Superseded: 'neutral',
}
const label: Record<ProposalStatus, string> = {
  Pending: 'Awaiting decision', Executed: 'Approved · executed', Failed: 'Approved · not executed', Rejected: 'Rejected', Withdrawn: 'Withdrawn', Superseded: 'Superseded',
}

export function ProposalStatusBadge({ status }: { status: ProposalStatus }) {
  return <Badge tone={tone[status]} dot pulse={status === 'Pending'}>{label[status]}</Badge>
}
