import { useMemo } from 'react'
import type { NetworkSnapshot } from '@/lib/types'
import { fmt } from '@/lib/format'
import { PALETTE, arc, byId, healthColor, liveProgress, project, quad, shipmentColor, truckT } from './geo'
import { useSimNow } from '@/features/simulation/live'
import { useTwin } from './store'
import { PlanOverlay2D } from './PlanOverlay'
import { ProposalGhosts2D } from './ProposalGhosts'
import { ago, gpsState } from '@/features/tracking/gps'
import { useRoute } from '@/features/tracking/useRoute'
import s from './twin.module.css'

/** Accessible 2D alternative to the 3D twin, drawn from the same snapshot and selection state. */
export function NetworkMap2D({ data }: { data: NetworkSnapshot }) {
  const { selection, hovered, layers, select, hover, enterWarehouse } = useTwin()
  const now = useSimNow(500)
  const route = useRoute(data)
  const wh = useMemo(() => byId(data.warehouses), [data.warehouses])
  const pts = data.warehouses.map(w => project(w.latitude, w.longitude))
  const pad = 6
  const minX = Math.min(...pts.map(p => p[0])) - pad, maxX = Math.max(...pts.map(p => p[0])) + pad
  const minZ = Math.min(...pts.map(p => p[1])) - pad, maxZ = Math.max(...pts.map(p => p[1])) + pad

  const curve = (aId: string, bId: string) => {
    const a = wh.get(aId)!, b = wh.get(bId)!
    const pa = project(a.latitude, a.longitude), pb = project(b.latitude, b.longitude)
    const { mid, length } = arc(pa, pb)
    // Bend perpendicular to the lane in 2D.
    const nx = -(pb[1] - pa[1]) / length, nz = (pb[0] - pa[0]) / length
    const c: [number, number] = [mid[0] + nx * length * 0.12, mid[1] + nz * length * 0.12]
    return { pa, pb, c }
  }

  return (
    <svg className={s.map2d} viewBox={`${minX} ${minZ} ${maxX - minX} ${maxZ - minZ}`} role="img" aria-label="Network map" onClick={() => select(null)}>
      <defs>
        <pattern id="grid2d" width="5" height="5" patternUnits="userSpaceOnUse"><path d="M5 0H0V5" fill="none" stroke="#221A1F" strokeWidth="0.08" /></pattern>
      </defs>
      <rect x={minX} y={minZ} width={maxX - minX} height={maxZ - minZ} fill="url(#grid2d)" />

      {layers.lanes && data.lanes.map(l => {
        const { pa, pb, c } = curve(l.originWarehouseId, l.destinationWarehouseId)
        const sel = selection?.kind === 'lane' && selection.id === l.id
        const hov = hovered === l.id
        return (
          <g key={l.id}>
            <path d={`M${pa[0]},${pa[1]} Q${c[0]},${c[1]} ${pb[0]},${pb[1]}`} fill="none"
              stroke={l.isDisrupted ? '#FF4B3E' : sel ? '#B5E33B' : hov ? '#FAA5BC' : '#F2557F'} strokeWidth={sel || hov ? 0.4 : 0.22}
              strokeDasharray={l.activeShipments ? undefined : '0.6 0.5'} opacity={l.activeShipments || sel ? 0.95 : 0.55} />
            <path d={`M${pa[0]},${pa[1]} Q${c[0]},${c[1]} ${pb[0]},${pb[1]}`} fill="none" stroke="transparent" strokeWidth={1.6} style={{ cursor: 'pointer' }}
              onClick={e => { e.stopPropagation(); select({ kind: 'lane', id: l.id }) }} onMouseEnter={() => hover(l.id)} onMouseLeave={() => hover(null)}>
              <title>{`${l.corridor} · ${fmt.km(l.distanceKm)}`}</title>
            </path>
          </g>
        )
      })}

      {layers.shipments && route.length > 1 && (
        <polyline points={route.map(([x, z]) => `${x},${z}`).join(' ')} fill="none" stroke={PALETTE.lime} strokeWidth={0.2} strokeLinejoin="round" pointerEvents="none" />
      )}

      {layers.shipments && data.shipments.map(sh => {
        const { pa, pb, c } = curve(sh.originWarehouseId, sh.destinationWarehouseId)
        // curve() is built origin → destination for this shipment, so progress maps directly onto it.
        const t = truckT(sh, liveProgress(sh, now))
        const p = sh.gps ? project(sh.gps.latitude, sh.gps.longitude) : quad(pa, c, pb, t)
        const gps = sh.gps && gpsState(sh.gps)
        const sel = selection?.kind === 'shipment' && selection.id === sh.id
        return (
          <g key={sh.id} transform={`translate(${p[0]},${p[1]})`} style={{ cursor: 'pointer' }} tabIndex={0} role="button"
            aria-label={`Shipment ${sh.number}, ${sh.status}${gps ? ', GPS position' : ''}`} onClick={e => { e.stopPropagation(); select({ kind: 'shipment', id: sh.id }) }}
            onKeyDown={e => e.key === 'Enter' && select({ kind: 'shipment', id: sh.id })}>
            {gps && <circle r={0.95} fill="none" stroke={gps === 'live' ? PALETTE.lime : PALETTE.muted} strokeWidth={0.14} />}
            <rect x={-0.55} y={-0.35} width={1.1} height={0.7} rx={0.15} fill={sel ? '#B5E33B' : shipmentColor(sh.status)} />
            <title>{`${sh.number} · ${sh.status} · ETA ${fmt.short(sh.eta)}${sh.gps ? ` · GPS ${ago(sh.gps.recordedAt)}` : ''}`}</title>
          </g>
        )
      })}

      <ProposalGhosts2D warehouses={wh} radius={w => 0.9 + Math.sqrt(w.capacityM3) / 40} />
      <PlanOverlay2D warehouses={wh} radius={w => 0.9 + Math.sqrt(w.capacityM3) / 40} />

      {data.warehouses.map((w, i) => {
        const [x, z] = pts[i]
        const sel = selection?.kind === 'warehouse' && selection.id === w.id
        const r = 0.9 + Math.sqrt(w.capacityM3) / 40
        return (
          <g key={w.id} transform={`translate(${x},${z})`} className={s.node2d} tabIndex={0} role="button"
            aria-label={`${w.name}, ${w.health}, ${fmt.percent(w.utilization, 0)} utilized`}
            onClick={e => { e.stopPropagation(); select({ kind: 'warehouse', id: w.id }) }}
            onDoubleClick={() => enterWarehouse(w.id)}
            onKeyDown={e => e.key === 'Enter' && select({ kind: 'warehouse', id: w.id })}>
            {layers.risk && <circle r={r + 0.7} fill="none" stroke={healthColor[w.health]} strokeWidth={0.18} opacity={0.8} />}
            <circle r={r} fill="#1B161A" stroke={sel ? '#B5E33B' : '#F67B9C'} strokeWidth={sel ? 0.3 : 0.18} />
            <circle r={r * Math.sqrt(Math.min(1, w.utilization))} fill="#C8173B" opacity={0.85} />
            {layers.labels && (
              <text y={-r - 1.1} textAnchor="middle" className={s.label2d}>{w.code} · {fmt.percent(w.utilization, 0)}</text>
            )}
          </g>
        )
      })}
    </svg>
  )
}
