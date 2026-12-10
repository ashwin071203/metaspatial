import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { ProposalDetail, ProposalPreview, ProposalSummary } from '@/lib/types'

export type ProposalFilter = 'pending' | 'all'

export const proposalKeys = {
  all: (w: string) => ['ws', w, 'proposals'] as const,
  list: (w: string, filter: ProposalFilter) => ['ws', w, 'proposals', 'list', filter] as const,
  forDirective: (w: string, directiveId: string) => ['ws', w, 'proposals', 'directive', directiveId] as const,
  detail: (w: string, id: string) => ['ws', w, 'proposals', 'detail', id] as const,
  previews: (w: string) => ['ws', w, 'proposals', 'previews'] as const,
}

export const useProposals = (w: string, filter: ProposalFilter, enabled = true) =>
  useQuery({
    queryKey: proposalKeys.list(w, filter),
    queryFn: () => api<ProposalSummary[]>(ws(w, filter === 'pending' ? '/proposals?status=Pending' : '/proposals')),
    enabled,
    staleTime: 30_000,
  })

export const useDirectiveProposals = (w: string, directiveId: string) =>
  useQuery({ queryKey: proposalKeys.forDirective(w, directiveId), queryFn: () => api<ProposalSummary[]>(ws(w, `/proposals?directiveId=${directiveId}`)), staleTime: 30_000 })

export const useProposal = (w: string, id: string | null) =>
  useQuery({ queryKey: proposalKeys.detail(w, id ?? ''), queryFn: () => api<ProposalDetail>(ws(w, `/proposals/${id}`)), enabled: !!id })

/** Pending proposals' routes, drawn on the twin as ghosts. */
export const useProposalPreviews = (w: string, enabled: boolean) =>
  useQuery({ queryKey: proposalKeys.previews(w), queryFn: () => api<ProposalPreview[]>(ws(w, '/proposals/previews')), enabled, staleTime: 30_000 })

/**
 * Whether a pending proposal is waiting on this member: they can decide, did not propose it, and their limit covers it.
 * Mirrors the server's rule for the navigation badge only; the API decides every request again.
 */
export const awaitsDecisionBy = (p: ProposalSummary, viewer: { userId: string; approvalLimit: number; canDecide: boolean }) =>
  viewer.canDecide && p.status === 'Pending' && p.proposedByUserId !== viewer.userId && viewer.approvalLimit >= p.totalCost

function settle(qc: QueryClient, w: string, d: ProposalDetail) {
  qc.setQueryData(proposalKeys.detail(w, d.proposal.id), d)
  void qc.invalidateQueries({ queryKey: proposalKeys.all(w) })
  void qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] })
}

export function useCreateProposal(w: string, directiveId: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (body: { optionKey: string; note: string | null }) =>
      api<ProposalDetail>(ws(w, `/directives/${directiveId}/proposals`), { method: 'POST', json: body }),
    onSuccess: d => settle(qc, w, d),
  })
}

export function useDecideProposal(w: string, id: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: ({ decision, comment }: { decision: 'approve' | 'reject'; comment: string | null }) =>
      api<ProposalDetail>(ws(w, `/proposals/${id}/${decision}`), { method: 'POST', json: { comment } }),
    onSuccess: d => {
      settle(qc, w, d)
      if (d.proposal.status === 'Executed') invalidateNetworkViews(qc, w)
    },
  })
}

export function useWithdrawProposal(w: string, id: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: () => api<ProposalDetail>(ws(w, `/proposals/${id}/withdraw`), { method: 'POST' }),
    onSuccess: d => settle(qc, w, d),
  })
}

/** Execution adds shipments and purchase orders, so every view of the network is stale. */
function invalidateNetworkViews(qc: QueryClient, w: string) {
  const live = new Set(['network', 'warehouse', 'overview', 'inventory', 'simulation-events'])
  return qc.invalidateQueries({ predicate: q => q.queryKey[0] === 'ws' && q.queryKey[1] === w && live.has(String(q.queryKey[2])) })
}

/** Applies a proposal change pushed over the workspace hub. */
export function applyProposalUpdate(qc: QueryClient, w: string, p: ProposalSummary) {
  void qc.invalidateQueries({ queryKey: proposalKeys.all(w) })
  if (p.status === 'Executed') void invalidateNetworkViews(qc, w)
}
