import { describe, expect, it } from 'vitest'
import type { DirectiveSummary } from '@/lib/types'
import { isNewer } from './api'

const base: DirectiveSummary = {
  id: 'd1', number: 'DIR-0001', text: 'Prevent stock-outs', intent: 'replenish', status: 'Queued', submittedBy: 'Test',
  submittedAt: '2026-10-01T00:00:00Z', simulationTime: '2026-10-01T00:00:00Z', completedAt: null, summary: null, error: null, tasksDone: 0, tasksTotal: 7,
}
const at = (status: DirectiveSummary['status'], tasksDone: number) => ({ ...base, status, tasksDone })

describe('directive progress ordering', () => {
  it('accepts forward progress', () => {
    expect(isNewer(at('Running', 0), at('Queued', 0))).toBe(true)
    expect(isNewer(at('Running', 3), at('Running', 2))).toBe(true)
    expect(isNewer(at('Completed', 7), at('Running', 6))).toBe(true)
    expect(isNewer(at('Failed', 1), at('Running', 1))).toBe(true)
  })
  it('ignores stale updates that arrive late (e.g. the 202 response after the run finished)', () => {
    expect(isNewer(at('Queued', 0), at('Completed', 7))).toBe(false)
    expect(isNewer(at('Running', 2), at('Running', 4))).toBe(false)
    expect(isNewer(at('Running', 6), at('Completed', 7))).toBe(false)
  })
})
