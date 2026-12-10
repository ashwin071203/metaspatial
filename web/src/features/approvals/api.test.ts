import { describe, expect, it } from 'vitest'
import type { ProposalSummary } from '@/lib/types'
import { awaitsDecisionBy } from './api'

const proposal = (over: Partial<ProposalSummary> = {}): ProposalSummary => ({
  id: 'p1', number: 'PRP-0001', directiveId: 'd1', directiveNumber: 'DIR-0001', optionKey: 'expedite', title: 'Expedite', status: 'Pending',
  totalCost: 300_000, netBenefit: 900_000, proposedByUserId: 'planner', proposedBy: 'Priya Planner', proposedAt: '2026-01-01T00:00:00Z',
  decidedBy: null, closedAt: null, outcome: null, ...over,
})
const logistics = { userId: 'logistics', approvalLimit: 500_000, canDecide: true }

describe('awaitsDecisionBy', () => {
  it('counts a pending proposal within the approver’s limit', () => {
    expect(awaitsDecisionBy(proposal(), logistics)).toBe(true)
    expect(awaitsDecisionBy(proposal({ totalCost: 500_000 }), logistics)).toBe(true)
  })

  it('never counts the approver’s own proposal (segregation of duties)', () => {
    expect(awaitsDecisionBy(proposal({ proposedByUserId: 'logistics' }), logistics)).toBe(false)
  })

  it('skips proposals above the limit, closed ones, and members who cannot decide', () => {
    expect(awaitsDecisionBy(proposal({ totalCost: 500_001 }), logistics)).toBe(false)
    expect(awaitsDecisionBy(proposal({ status: 'Executed' }), logistics)).toBe(false)
    expect(awaitsDecisionBy(proposal(), { ...logistics, canDecide: false })).toBe(false)
  })
})
