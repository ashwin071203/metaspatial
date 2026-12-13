import { describe, expect, it } from 'vitest'
import type { Shipment, SimulationState } from '@/lib/types'
import { liveProgress, truckT } from '@/features/twin/geo'
import { simNowMs, speedLabel, useSimLive } from './live'

const state = (over: Partial<SimulationState> = {}): SimulationState => ({
  simulationTime: '2026-10-01T00:30:00Z', running: true, speed: 600, allowedSpeeds: [60, 600, 3600, 14400], baselineTime: null, ...over,
})

describe('simulation clock interpolation', () => {
  const base = Date.parse('2026-10-01T00:30:00Z')
  it('holds still while paused', () => expect(simNowMs(state({ running: false }), 0, 5000)).toBe(base))
  it('advances at the configured speed between pushes', () => expect(simNowMs(state(), 1000, 2000)).toBe(base + 1000 * 600))
  it('never extrapolates far past the last push', () => expect(simNowMs(state(), 0, 60_000)).toBe(base + 2500 * 600))
  it('follows real time in a live workspace', () =>
    expect(Math.abs(simNowMs(state({ isLive: true, running: false }), 0, 0)! - Date.now())).toBeLessThan(1000))
  it('labels speeds', () => expect(speedLabel(3600)).toBe('1 h/s'))
})

describe('live shipment progress', () => {
  const sh = { status: 'InTransit', departedAt: '2026-10-01T00:00:00Z', eta: '2026-10-01T10:00:00Z', progress: 0.1 } as Shipment
  it('derives progress from departure and ETA', () => expect(liveProgress(sh, Date.parse('2026-10-01T05:00:00Z'))).toBeCloseTo(0.5))
  it('clamps after arrival time', () => expect(liveProgress(sh, Date.parse('2026-10-02T00:00:00Z'))).toBe(1))
  it('uses the server figure without a clock', () => expect(liveProgress(sh, null)).toBe(0.1))
  it('parks planned vehicles at the origin', () => expect(truckT({ ...sh, status: 'Planned' }, 0.8)).toBe(0.03))
})

describe('event buffer', () => {
  it('dedupes, orders newest first, and clears on reset', () => {
    const ev = (id: string, at: string, kind = 'ShipmentDeparted') =>
      ({ id, occurredAt: at, kind, severity: 'Info', title: id, detail: null, warehouseId: null, shipmentId: null, productId: null }) as never
    const store = useSimLive.getState()
    store.reset('w')
    store.pushEvents([ev('a', '2026-10-01T01:00:00Z'), ev('b', '2026-10-01T02:00:00Z')])
    store.pushEvents([ev('b', '2026-10-01T02:00:00Z')])
    expect(useSimLive.getState().recent.map(e => e.id)).toEqual(['b', 'a'])
    store.pushEvents([ev('r', '2026-10-01T00:30:00Z', 'ClockReset')])
    expect(useSimLive.getState().recent.map(e => e.id)).toEqual(['r'])
  })
})
