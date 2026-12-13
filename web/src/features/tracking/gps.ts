import type { GpsFix, Shipment, WarehouseSummary } from '@/lib/types'
import { liveProgress } from '@/features/twin/geo'

type Point = { latitude: number; longitude: number }

/** Straight-line distance in km. */
export function distanceKm(a: Point, b: Point) {
  const rad = Math.PI / 180
  const h = Math.sin(((b.latitude - a.latitude) * rad) / 2) ** 2
    + Math.cos(a.latitude * rad) * Math.cos(b.latitude * rad) * Math.sin(((b.longitude - a.longitude) * rad) / 2) ** 2
  return 12742 * Math.asin(Math.min(1, Math.sqrt(h)))
}

/** The phone reports every 15 seconds; after this long without news the position is old, not live. */
export const FRESH_MS = 2 * 60_000

export type GpsState = 'live' | 'lost' | 'stopped'
export function gpsState(gps: Pick<GpsFix, 'sharing' | 'recordedAt'>, now = Date.now()): GpsState {
  if (!gps.sharing) return 'stopped'
  return now - Date.parse(gps.recordedAt) <= FRESH_MS ? 'live' : 'lost'
}

export function ago(iso: string, now = Date.now()) {
  const min = Math.floor(Math.max(0, now - Date.parse(iso)) / 60_000)
  if (min < 1) return 'just now'
  if (min < 60) return `${min} min ago`
  return min < 48 * 60 ? `${Math.floor(min / 60)} h ago` : `${Math.floor(min / 1440)} days ago`
}

/** Journey progress: from the truck's real position when there is one, otherwise the estimate from departure and ETA. */
export function journeyProgress(sh: Shipment, simNow: number | null, warehouses: Map<string, WarehouseSummary>) {
  const a = warehouses.get(sh.originWarehouseId), b = warehouses.get(sh.destinationWarehouseId)
  if (!sh.gps || !a || !b) return liveProgress(sh, simNow)
  const done = distanceKm(a, sh.gps), left = distanceKm(sh.gps, b)
  return done + left === 0 ? 1 : done / (done + left)
}
