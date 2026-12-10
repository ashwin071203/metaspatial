import { Suspense, useEffect, useMemo, useState } from 'react'
import { Canvas, useThree } from '@react-three/fiber'
import { Html } from '@react-three/drei'
import * as THREE from 'three'
import type { DaySnapshot, Lane, WarehouseSummary } from '@/lib/types'
import { fmt } from '@/lib/format'
import { PALETTE, arc, healthColor, project } from '@/features/twin/geo'
import { Building, StudioLights, TruckModel } from '@/features/twin/models'
import s from './studio.module.css'

/** One of the two worlds: the same network geometry, coloured by that world's state at the chosen day. */
export function WorldCanvas({ label, tone, warehouses, lanes, day }: {
  label: string; tone: 'control' | 'variant'; warehouses: WarehouseSummary[]; lanes: Lane[]; day: DaySnapshot | undefined
}) {
  const sites = useMemo(() => new Map(day?.sites.map(x => [x.warehouseId, x]) ?? []), [day])
  const laneDays = useMemo(() => new Map(day?.lanes.map(x => [x.laneId, x]) ?? []), [day])
  const byId = useMemo(() => new Map(warehouses.map(w => [w.id, w])), [warehouses])
  const [overlay, setOverlay] = useState<HTMLDivElement | null>(null)

  return (
    <figure className={s.world} data-tone={tone}>
      <figcaption className={s.worldCaption}>
        <span className={s.worldKey} aria-hidden />
        {label}
      </figcaption>
      {/* Two canvases share the GPU, so the worlds use the light rendering path: no shadows, reflections or post-processing. */}
      <Canvas frameloop="demand" dpr={[1, 1.5]} camera={{ fov: 38, near: 0.1, far: 300, position: [0, 40, 30] }}
        gl={{ antialias: true, powerPreference: 'high-performance' }} aria-label={`${label}: 3D network on the selected day`}
>
        <color attach="background" args={[PALETTE.bg]} />
        <fog attach="fog" args={[PALETTE.bg, 90, 170]} />
        <FitCamera warehouses={warehouses} />
        <Suspense fallback={null}>
          <StudioLights quality="low" extent={36} />
          <mesh rotation-x={-Math.PI / 2} position-y={-0.01}>
            <circleGeometry args={[44, 64]} />
            <meshStandardMaterial color={PALETTE.floor} roughness={0.95} />
          </mesh>
          {lanes.map(l => {
            const a = byId.get(l.originWarehouseId), b = byId.get(l.destinationWarehouseId)
            const ld = laneDays.get(l.id)
            return a && b ? <WorldLane key={l.id} a={a} b={b} closed={ld?.closed ?? false} inTransit={ld?.inTransit ?? 0} /> : null
          })}
          {warehouses.map(w => {
            const site = sites.get(w.id)
            const [x, z] = project(w.latitude, w.longitude)
            const width = 1.4 + Math.sqrt(w.capacityM3) / 28
            const height = w.kind === 'Hub' ? 1.25 : 0.95
            const health = site?.health ?? 'healthy'
            return (
              <group key={w.id} position={[x, 0, z]}>
                <mesh rotation-x={-Math.PI / 2} position-y={0.012}>
                  <ringGeometry args={[width * 1.05, width * 1.05 + 0.16, 64]} />
                  <meshBasicMaterial color={healthColor[health]} toneMapped={false} />
                </mesh>
                <Building width={width} depth={width * 0.7} height={height} hub={w.kind === 'Hub'} fill={Math.max(0.04, Math.min(1, site?.utilization ?? 0))}
                  fillColor={health === 'critical' ? healthColor.critical : PALETTE.pink} docks={w.dockCount} selected={false} hovered={false} quality="low" />
              </group>
            )
          })}
        </Suspense>
        {/* Labels go into an overlay we own, mounted only once it exists, so none can race the canvas being attached. */}
        {overlay && warehouses.map(w => {
          const site = sites.get(w.id)
          const [x, z] = project(w.latitude, w.longitude)
          const height = w.kind === 'Hub' ? 1.25 : 0.95
          return (
            <Html key={w.id} portal={{ current: overlay }} position={[x, height + 0.9, z]} center zIndexRange={[10, 0]} className={s.worldLabel}>
              <strong>{w.code}</strong>
              {site && site.stockouts > 0 ? <em data-health="critical">{site.stockouts} out</em>
                : site && site.critical > 0 ? <em data-health="warning">{site.critical} low</em> : null}
            </Html>
          )
        })}
      </Canvas>
      <div ref={setOverlay} className={s.worldOverlay} aria-hidden />
      {day && (
        <div className={s.worldStats} aria-label={`${label} on day ${day.day}`}>
          <span><b>{fmt.number(day.sites.reduce((n, x) => n + x.lostUnits, 0))}</b> lost to date</span>
          <span><b>{day.sites.reduce((n, x) => n + x.stockouts, 0)}</b> SKUs out</span>
          <span><b>{day.lanes.filter(x => x.closed).length}</b> lanes closed</span>
        </div>
      )}
    </figure>
  )
}

function curve(a: WarehouseSummary, b: WarehouseSummary) {
  const pa = project(a.latitude, a.longitude), pb = project(b.latitude, b.longitude)
  const { mid, height } = arc(pa, pb)
  return new THREE.QuadraticBezierCurve3(new THREE.Vector3(pa[0], 0.2, pa[1]), new THREE.Vector3(mid[0], height, mid[1]), new THREE.Vector3(pb[0], 0.2, pb[1]))
}

/** A lane; a closed one is drawn broken in the critical colour. Trucks on the road that day sit along it. */
function WorldLane({ a, b, closed, inTransit }: { a: WarehouseSummary; b: WarehouseSummary; closed: boolean; inTransit: number }) {
  const c = useMemo(() => curve(a, b), [a, b])
  const pieces = useMemo(() => {
    if (!closed) return [c]
    const n = 14
    return Array.from({ length: n }, (_, i) => i).filter(i => i % 2 === 0).map(i => {
      const pts = Array.from({ length: 6 }, (_, k) => c.getPoint((i + k / 5) / n))
      return new THREE.CatmullRomCurve3(pts)
    })
  }, [c, closed])
  const trucks = Math.min(3, inTransit)
  const color = closed ? healthColor.critical : PALETTE.pink
  return (
    <group>
      {pieces.map((p, i) => (
        <mesh key={i}>
          <tubeGeometry args={[p, closed ? 8 : 64, closed ? 0.08 : 0.05, 8, false]} />
          <meshBasicMaterial color={color} transparent opacity={closed ? 0.95 : 0.6} toneMapped={false} />
        </mesh>
      ))}
      {Array.from({ length: trucks }, (_, i) => {
        const t = (i + 1) / (trucks + 1)
        const p = c.getPoint(t), ahead = c.getPoint(Math.min(1, t + 0.01))
        return (
          <group key={i} position={p} scale={0.55} rotation-y={Math.atan2(ahead.x - p.x, ahead.z - p.z)}>
            <TruckModel color={closed ? healthColor.warning : PALETTE.pinkSoft} glow={0.6} />
          </group>
        )
      })}
    </group>
  )
}

/** Frames the whole network: the panels are narrower than the twin, so the view is fitted to the sites' footprint. */
function FitCamera({ warehouses }: { warehouses: WarehouseSummary[] }) {
  const camera = useThree(st => st.camera)
  const invalidate = useThree(st => st.invalidate)
  useEffect(() => {
    if (warehouses.length === 0) return
    const pts = warehouses.map(w => project(w.latitude, w.longitude))
    const cx = pts.reduce((a, p) => a + p[0], 0) / pts.length
    const cz = pts.reduce((a, p) => a + p[1], 0) / pts.length
    const extent = Math.max(4, ...pts.map(p => Math.hypot(p[0] - cx, p[1] - cz)))
    camera.position.set(cx, extent * 2.1 + 6, cz + extent * 1.5 + 5)
    camera.lookAt(cx, 0, cz)
    camera.updateMatrixWorld()
    invalidate()
  }, [camera, invalidate, warehouses])
  return null
}
