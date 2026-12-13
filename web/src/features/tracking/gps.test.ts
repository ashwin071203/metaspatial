import { describe, expect, it } from 'vitest'
import type { Shipment, WarehouseSummary } from '@/lib/types'
import { ago, distanceKm, gpsState, journeyProgress } from './gps'

const chennai = { latitude: 13.08, longitude: 80.27 }, madurai = { latitude: 9.93, longitude: 78.12 }
const at = '2026-10-01T10:00:00Z', t0 = Date.parse(at)

describe('GPS positions', () => {
  it('measures straight-line distance', () => expect(distanceKm(chennai, madurai)).toBeCloseTo(422, -1))
  it('is live only while sharing and recent', () => {
    expect(gpsState({ sharing: true, recordedAt: at }, t0 + 60_000)).toBe('live')
    expect(gpsState({ sharing: true, recordedAt: at }, t0 + 180_000)).toBe('lost')
    expect(gpsState({ sharing: false, recordedAt: at }, t0)).toBe('stopped')
  })
  it('says how old a position is', () => {
    expect(ago(at, t0 + 5_000)).toBe('just now')
    expect(ago(at, t0 + 7 * 60_000)).toBe('7 min ago')
    expect(ago(at, t0 + 3 * 3_600_000)).toBe('3 h ago')
  })
  it('takes progress from the real position, and from the ETA only without one', () => {
    const wh = new Map([['a', chennai], ['b', madurai]]) as unknown as Map<string, WarehouseSummary>
    const sh = { originWarehouseId: 'a', destinationWarehouseId: 'b', status: 'InTransit', departedAt: at, eta: '2026-10-01T20:00:00Z', progress: 0, gps: null } as Shipment
    expect(journeyProgress(sh, t0 + 9 * 3_600_000, wh)).toBeCloseTo(0.9)
    const gps = { latitude: 11.505, longitude: 79.195, accuracyM: 10, speedKmh: null, heading: null, recordedAt: at, sharing: true }
    expect(journeyProgress({ ...sh, gps }, t0 + 9 * 3_600_000, wh)).toBeCloseTo(0.5, 1)
  })
})
