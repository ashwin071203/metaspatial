import type { Health, Shipment, WarehouseSummary } from '@/lib/types'

/** Equirectangular projection of the South India network into scene units (1° ≈ 5 units). */
const CENTER = { lat: 14.1, lon: 78.5 }
const SCALE = 5

export function project(lat: number, lon: number): [number, number] {
  return [(lon - CENTER.lon) * SCALE, -(lat - CENTER.lat) * SCALE]
}

/** The twin's colours, mirroring the design tokens (three.js materials cannot read CSS variables). */
export const PALETTE = {
  bg: '#0E0B0D', floor: '#120E11', panel: '#1B161A', line: '#372D33',
  pink: '#F2557F', pinkSoft: '#FAA5BC', pinkPale: '#FFD0DD', crimson: '#C8173B', crimsonDeep: '#6E0C20',
  lime: '#B5E33B', limeSoft: '#C9EF6B', muted: '#9A8B92', white: '#F7F1F3', ghost: '#FFC2D3',
} as const

export const healthColor: Record<Health, string> = { healthy: '#3FD6A2', warning: '#F5A524', critical: '#FF4B3E' }
export const shipmentColor = (s: Shipment['status']) => (s === 'Delayed' ? '#F5A524' : s === 'InTransit' ? PALETTE.pinkSoft : PALETTE.muted)

/** Arc control point: raised midpoint so lanes read as routes rather than straight lines. */
export function arc(a: [number, number], b: [number, number]) {
  const dx = b[0] - a[0], dz = b[1] - a[1]
  const length = Math.hypot(dx, dz)
  return { mid: [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2] as [number, number], height: Math.max(1.2, length * 0.14), length }
}

/** Point on a quadratic Bézier (2D) — shared by the 2D map. */
export function quad(a: [number, number], c: [number, number], b: [number, number], t: number): [number, number] {
  const u = 1 - t
  return [u * u * a[0] + 2 * u * t * c[0] + t * t * b[0], u * u * a[1] + 2 * u * t * c[1] + t * t * b[1]]
}

export function byId(warehouses: WarehouseSummary[]) {
  return new Map(warehouses.map(w => [w.id, w]))
}

export const CATEGORY_COLORS: Record<string, string> = {
  Smartphones: '#F2557F', Laptops: '#FAA5BC', Televisions: '#E0304F', Audio: '#F67B9C',
  Networking: '#B23A5C', Accessories: '#FFD0DD', Appliances: '#C8173B', Wearables: '#B5E33B',
}

/**
 * Journey progress at a given simulation time, computed from departure and ETA so vehicles move smoothly
 * between data refreshes. Falls back to the server's figure when there is no live clock.
 */
export function liveProgress(sh: Shipment, nowMs: number | null): number {
  if ((sh.status !== 'InTransit' && sh.status !== 'Delayed') || nowMs === null || !sh.departedAt) return sh.progress
  const dep = Date.parse(sh.departedAt), eta = Date.parse(sh.eta)
  if (eta <= dep) return 1
  return Math.min(1, Math.max(0, (nowMs - dep) / (eta - dep)))
}

/** Where to draw a vehicle along its lane: parked near the origin until it departs, never quite inside a site. */
export const truckT = (sh: Shipment, progress: number) =>
  sh.status === 'Planned' || sh.status === 'Loading' ? 0.03 : Math.min(0.97, Math.max(0.03, progress))
