import { useMemo } from 'react'
import { Link, useParams } from 'react-router'
import { motion } from 'motion/react'
import { Line } from '@react-three/drei'
import * as THREE from 'three'
import { Sparkles, X } from 'lucide-react'
import type { WarehouseSummary } from '@/lib/types'
import { Button } from '@/components/ui'
import { arc, project } from './geo'
import { riskBand, riskText } from './risk'
import { useTwin, type PlanOverlay } from './store'
import s from './twin.module.css'

const LIME = '#B5E33B'


/** The plan overlay for the current workspace, if one is shown. */
export function useActivePlan(): PlanOverlay | null {
  const { workspaceId = '' } = useParams()
  const plan = useTwin(st => st.plan)
  return plan && plan.workspaceId === workspaceId ? plan : null
}

/** 3D: lime rings on the sites the plan concerns, raised lime arcs with arrowheads for each proposed transfer. */
export function PlanOverlay3D({ warehouses }: { warehouses: Map<string, WarehouseSummary> }) {
  const plan = useActivePlan()
  if (!plan) return null
  return (
    <group>
      {plan.risk?.map(r => {
        const w = warehouses.get(r.warehouseId)
        if (!w) return null
        const [x, z] = project(w.latitude, w.longitude)
        const radius = 1.4 + Math.sqrt(w.capacityM3) / 28
        const p = r.withPlan ?? r.probability
        return (
          <mesh key={`risk-${r.warehouseId}`} rotation-x={-Math.PI / 2} position={[x, 0.02, z]}>
            <ringGeometry args={[radius * 1.36, radius * (1.42 + p * 0.5), 64]} />
            <meshBasicMaterial color={riskBand(p)} transparent opacity={0.85} toneMapped={false} />
          </mesh>
        )
      })}
      {plan.warehouseIds.map(id => {
        const w = warehouses.get(id)
        if (!w) return null
        const [x, z] = project(w.latitude, w.longitude)
        const r = 1.4 + Math.sqrt(w.capacityM3) / 28
        return (
          <mesh key={id} rotation-x={-Math.PI / 2} position={[x, 0.03, z]}>
            <ringGeometry args={[r * 1.18, r * 1.3, 64]} />
            <meshBasicMaterial color={LIME} transparent opacity={0.9} />
          </mesh>
        )
      })}
      {plan.moves.map((m, i) => {
        const a = warehouses.get(m.fromId), b = warehouses.get(m.toId)
        return a && b ? <MoveArc key={`${m.fromId}-${m.toId}-${i}`} a={a} b={b} /> : null
      })}
    </group>
  )
}

function MoveArc({ a, b }: { a: WarehouseSummary; b: WarehouseSummary }) {
  const { points, tip, dir } = useMemo(() => {
    const pa = project(a.latitude, a.longitude), pb = project(b.latitude, b.longitude)
    const { mid, height } = arc(pa, pb)
    const curve = new THREE.QuadraticBezierCurve3(new THREE.Vector3(pa[0], 0.3, pa[1]), new THREE.Vector3(mid[0], height * 1.55 + 0.6, mid[1]),
      new THREE.Vector3(pb[0], 0.3, pb[1]))
    const pts = curve.getPoints(64)
    const t = 0.9
    return { points: pts, tip: curve.getPoint(t), dir: curve.getTangent(t).normalize() }
  }, [a, b])
  const quaternion = useMemo(() => new THREE.Quaternion().setFromUnitVectors(new THREE.Vector3(0, 1, 0), dir), [dir])
  return (
    <group>
      <Line points={points} color={LIME} lineWidth={2.6} dashed dashSize={0.6} gapSize={0.35} transparent opacity={0.95} />
      <mesh position={tip} quaternion={quaternion}>
        <coneGeometry args={[0.28, 0.7, 16]} />
        <meshBasicMaterial color={LIME} />
      </mesh>
    </group>
  )
}

/** 2D equivalent, drawn into the map's SVG coordinate space. */
export function PlanOverlay2D({ warehouses, radius }: { warehouses: Map<string, WarehouseSummary>; radius: (w: WarehouseSummary) => number }) {
  const plan = useActivePlan()
  if (!plan) return null
  return (
    <g pointerEvents="none">
      <defs>
        <marker id="plan-arrow" viewBox="0 0 10 10" refX="8" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse">
          <path d="M0,0 L10,5 L0,10 z" fill={LIME} />
        </marker>
      </defs>
      {plan.moves.map((m, i) => {
        const a = warehouses.get(m.fromId), b = warehouses.get(m.toId)
        if (!a || !b) return null
        const pa = project(a.latitude, a.longitude), pb = project(b.latitude, b.longitude)
        const { mid, length } = arc(pa, pb)
        // Bend to the opposite side of the lane so the proposal never hides the lane itself.
        const nx = (pb[1] - pa[1]) / length, nz = -(pb[0] - pa[0]) / length
        const c: [number, number] = [mid[0] + nx * length * 0.2, mid[1] + nz * length * 0.2]
        const shrink = (p: [number, number], toward: [number, number], by: number): [number, number] => {
          const dx = toward[0] - p[0], dz = toward[1] - p[1], d = Math.hypot(dx, dz) || 1
          return [p[0] + (dx / d) * by, p[1] + (dz / d) * by]
        }
        const start = shrink(pa, c, radius(a) + 0.4), end = shrink(pb, c, radius(b) + 0.9)
        return (
          <g key={`${m.fromId}-${m.toId}-${i}`}>
            <path d={`M${start[0]},${start[1]} Q${c[0]},${c[1]} ${end[0]},${end[1]}`} fill="none" stroke={LIME} strokeWidth={0.32}
              strokeDasharray="0.9 0.5" markerEnd="url(#plan-arrow)" />
            <text x={c[0]} y={c[1]} textAnchor="middle" className={s.planLabel2d}>{m.units.toLocaleString('en-IN')} u · {m.trucks} truck{m.trucks === 1 ? '' : 's'}</text>
          </g>
        )
      })}
      {plan.warehouseIds.map(id => {
        const w = warehouses.get(id)
        if (!w) return null
        const [x, z] = project(w.latitude, w.longitude)
        return <circle key={id} cx={x} cy={z} r={radius(w) + 1.35} fill="none" stroke={LIME} strokeWidth={0.26} />
      })}
      {plan.risk?.map(r => {
        const w = warehouses.get(r.warehouseId)
        if (!w) return null
        const [x, z] = project(w.latitude, w.longitude)
        const p = r.withPlan ?? r.probability
        return (
          <g key={`risk-${r.warehouseId}`}>
            <circle cx={x} cy={z} r={radius(w) + 1.9} fill="none" stroke={riskBand(p)} strokeWidth={0.3 + p * 0.4} />
            <text x={x} y={z + radius(w) + 3.4} textAnchor="middle" className={s.planLabel2d}>P(stock-out) {riskText(r)}</text>
          </g>
        )
      })}
    </g>
  )
}

/** Banner naming the plan on screen, with a way back to the directive and a way to clear the overlay. */
export function PlanBanner() {
  const plan = useActivePlan()
  const { workspaceId = '' } = useParams()
  const showPlan = useTwin(st => st.showPlan)
  if (!plan) return null
  return (
    <motion.div className={s.planBanner} initial={{ opacity: 0, y: -6 }} animate={{ opacity: 1, y: 0 }} role="status">
      <Sparkles size={14} color={LIME} aria-hidden />
      <div className={s.planBannerText}>
        <strong>{plan.number} {plan.kind}</strong>
        <span>{plan.headline}</span>
        {plan.risk && plan.risk.length > 0 && (
          <span>Predicted stock-out risk (worst position per site{plan.risk.some(r => r.withPlan !== null) ? ', as is → with plan' : ''}): {plan.risk.slice(0, 4).map(r => `${r.code} ${riskText(r)}`).join(' · ')}</span>
        )}
      </div>
      <Link to={`/w/${workspaceId}/${plan.link}`} className={s.planBannerLink}>Open</Link>
      <Button size="sm" variant="ghost" iconOnly icon={<X size={14} />} aria-label="Clear plan overlay" onClick={() => showPlan(null)} />
    </motion.div>
  )
}
