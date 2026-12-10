import { useMemo } from 'react'
import { Link, useParams } from 'react-router'
import { Line } from '@react-three/drei'
import * as THREE from 'three'
import { Ghost } from 'lucide-react'
import type { ProposalPreview, WarehouseSummary } from '@/lib/types'
import { fmt } from '@/lib/format'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import { useProposalPreviews } from '@/features/approvals/api'
import { arc, project } from './geo'
import { useTwin } from './store'
import s from './twin.module.css'

const GHOST = '#FFC2D3'
const MAX_TRUCKS_DRAWN = 6

/** Pending proposals to draw as ghosts: the layer is on, the member may read proposals, and the one opened as the plan is left to the plan overlay. */
export function useGhosts(): ProposalPreview[] {
  const { workspaceId = '' } = useParams()
  const { can } = useWorkspace()
  const on = useTwin(st => st.layers.proposals)
  const plan = useTwin(st => st.plan)
  const q = useProposalPreviews(workspaceId, on && can(P.agentsRead))
  return useMemo(() => {
    if (!on || !q.data) return []
    const shown = plan?.workspaceId === workspaceId && plan.kind === 'proposal' ? plan.sourceId : null
    return q.data.filter(p => p.id !== shown)
  }, [on, q.data, plan, workspaceId])
}

/** 3D: each pending proposal's transfers as faint, lower arcs carrying translucent trucks, and faint rings where it would buy stock. */
export function ProposalGhosts3D({ warehouses }: { warehouses: Map<string, WarehouseSummary> }) {
  const ghosts = useGhosts()
  if (!ghosts.length) return null
  return (
    <group>
      {ghosts.flatMap(g => [
        ...g.moves.map((m, i) => {
          const a = warehouses.get(m.fromWarehouseId), b = warehouses.get(m.toWarehouseId)
          return a && b ? <GhostArc key={`${g.id}-m${i}`} a={a} b={b} trucks={m.trucks} /> : null
        }),
        ...g.purchaseWarehouseIds.map(id => {
          const w = warehouses.get(id)
          if (!w) return null
          const [x, z] = project(w.latitude, w.longitude)
          const r = 1.4 + Math.sqrt(w.capacityM3) / 28
          return (
            <mesh key={`${g.id}-p${id}`} rotation-x={-Math.PI / 2} position={[x, 0.025, z]}>
              <ringGeometry args={[r * 1.36, r * 1.44, 64]} />
              <meshBasicMaterial color={GHOST} transparent opacity={0.4} depthWrite={false} />
            </mesh>
          )
        }),
      ])}
    </group>
  )
}

function GhostArc({ a, b, trucks }: { a: WarehouseSummary; b: WarehouseSummary; trucks: number }) {
  const { points, bodies } = useMemo(() => {
    const pa = project(a.latitude, a.longitude), pb = project(b.latitude, b.longitude)
    const { mid, height } = arc(pa, pb)
    const curve = new THREE.QuadraticBezierCurve3(new THREE.Vector3(pa[0], 0.25, pa[1]), new THREE.Vector3(mid[0], height * 1.2 + 0.4, mid[1]),
      new THREE.Vector3(pb[0], 0.25, pb[1]))
    const n = Math.min(trucks, MAX_TRUCKS_DRAWN)
    const up = new THREE.Vector3(1, 0, 0)
    // Trucks are spread along the route, as they would be in convoy once departed.
    const bodies = Array.from({ length: n }, (_, i) => {
      const t = 0.18 + (0.64 * (i + 0.5)) / n
      const q = new THREE.Quaternion().setFromUnitVectors(up, curve.getTangent(t).normalize())
      return { position: curve.getPoint(t), quaternion: q }
    })
    return { points: curve.getPoints(48), bodies }
  }, [a, b, trucks])
  return (
    <group>
      <Line points={points} color={GHOST} lineWidth={1.6} dashed dashSize={0.35} gapSize={0.35} transparent opacity={0.55} depthWrite={false} />
      {bodies.map((t, i) => (
        <mesh key={i} position={t.position} quaternion={t.quaternion}>
          <boxGeometry args={[0.62, 0.3, 0.3]} />
          <meshBasicMaterial color={GHOST} transparent opacity={0.38} depthWrite={false} />
        </mesh>
      ))}
    </group>
  )
}

/** 2D equivalent in the map's SVG space: faint dashed routes bent to the plan side, labelled with the proposal number. */
export function ProposalGhosts2D({ warehouses, radius }: { warehouses: Map<string, WarehouseSummary>; radius: (w: WarehouseSummary) => number }) {
  const ghosts = useGhosts()
  if (!ghosts.length) return null
  return (
    <g pointerEvents="none" opacity={0.75}>
      {ghosts.flatMap(g => [
        ...g.moves.map((m, i) => {
          const a = warehouses.get(m.fromWarehouseId), b = warehouses.get(m.toWarehouseId)
          if (!a || !b) return null
          const pa = project(a.latitude, a.longitude), pb = project(b.latitude, b.longitude)
          const { mid, length } = arc(pa, pb)
          const nx = (pb[1] - pa[1]) / length, nz = -(pb[0] - pa[0]) / length
          const c: [number, number] = [mid[0] + nx * length * 0.3, mid[1] + nz * length * 0.3]
          return (
            <g key={`${g.id}-m${i}`}>
              <path d={`M${pa[0]},${pa[1]} Q${c[0]},${c[1]} ${pb[0]},${pb[1]}`} fill="none" stroke={GHOST} strokeWidth={0.2} strokeDasharray="0.5 0.5" />
              <text x={c[0]} y={c[1]} textAnchor="middle" className={s.ghostLabel2d}>{g.number} · {m.trucks} truck{m.trucks === 1 ? '' : 's'}</text>
            </g>
          )
        }),
        ...g.purchaseWarehouseIds.map(id => {
          const w = warehouses.get(id)
          if (!w) return null
          const [x, z] = project(w.latitude, w.longitude)
          return <circle key={`${g.id}-p${id}`} cx={x} cy={z} r={radius(w) + 1.9} fill="none" stroke={GHOST} strokeWidth={0.16} strokeDasharray="0.4 0.4" />
        }),
      ])}
    </g>
  )
}

/** Names the ghosts on screen, so a faint arc is never unexplained, and links each to its decision. */
export function GhostLegend() {
  const ghosts = useGhosts()
  const { workspaceId = '' } = useParams()
  const mode = useTwin(st => st.mode)
  if (!ghosts.length || mode !== 'network') return null
  return (
    <div className={s.ghostLegend} role="note" aria-label="Pending proposals on the map">
      <div className={s.ghostLegendHead}><Ghost size={13} aria-hidden /> Awaiting decision · not yet in the simulation</div>
      <ul>
        {ghosts.slice(0, 4).map(g => (
          <li key={g.id}>
            <Link to={`/w/${workspaceId}/approvals?p=${g.id}`}><span className="mono">{g.number}</span> {g.title}</Link>
            <span>{fmt.inr(g.totalCost)}</span>
          </li>
        ))}
        {ghosts.length > 4 && <li className={s.ghostMore}>and {ghosts.length - 4} more</li>}
      </ul>
    </div>
  )
}
