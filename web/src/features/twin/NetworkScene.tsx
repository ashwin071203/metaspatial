import { useEffect, useMemo, useRef } from 'react'
import { useFrame, useThree } from '@react-three/fiber'
import { CameraControls, Grid, Line, Sparkles } from '@react-three/drei'
import * as THREE from 'three'
import type { NetworkSnapshot, Shipment, WarehouseSummary } from '@/lib/types'
import { fmt } from '@/lib/format'
import { PALETTE, arc, byId, healthColor, liveProgress, project, shipmentColor, truckT } from './geo'
import { readSimNow, useSimLive } from '@/features/simulation/live'
import { useTwin } from './store'
import { LabelProjector, usePublishLabels, type LabelSpec } from './labels'
import { PlanOverlay3D } from './PlanOverlay'
import { ProposalGhosts3D } from './ProposalGhosts'
import { AmbientDriver, Building, Effects, HoloFloor, PulseRing, StudioLights, TruckModel } from './models'
import { prefersReducedMotion, useQuality } from './quality'
import { gpsState } from '@/features/tracking/gps'
import { useRoute } from '@/features/tracking/useRoute'

// Target sits slightly south of the network centre so the map clears the KPI strip.
const OVERVIEW: [number, number, number, number, number, number] = [2, 34, 31, 0, 0, 4.5]

// The camera must stay above the table however far the user scrolls or drags. Panning keeps the look-at point over the
// network (sites span about x ±7, z ±17), zoom-out is capped, and the table is wide enough that even the farthest, most
// tilted camera (distance × sin(max tilt) + the farthest look-at point) is still over it, so its rim never cuts across the view.
const PAN_BOUNDS = new THREE.Box3(new THREE.Vector3(-8, 0, -17), new THREE.Vector3(8, 4, 16))
const MAX_DISTANCE = 52
const MAX_POLAR = Math.PI / 2.3
const FLOOR_RADIUS = Math.ceil(MAX_DISTANCE * Math.sin(MAX_POLAR) + Math.hypot(8, 17)) + 4

const size = (w: WarehouseSummary) => {
  const width = 1.4 + Math.sqrt(w.capacityM3) / 28
  return { width, depth: width * 0.7, height: w.kind === 'Hub' ? 1.25 : 0.95 }
}

export function NetworkScene({ data }: { data: NetworkSnapshot }) {
  const controls = useRef<CameraControls>(null)
  const quality = useQuality()
  const selection = useTwin(st => st.selection)
  const nonce = useTwin(st => st.cameraNonce)
  const layers = useTwin(st => st.layers)
  const select = useTwin(st => st.select)
  const warehouses = useMemo(() => byId(data.warehouses), [data.warehouses])
  const route = useRoute(data)
  const labels = useMemo<LabelSpec[]>(() => data.warehouses.map(w => {
    const [x, z] = project(w.latitude, w.longitude)
    const { height } = size(w)
    return { id: w.id, position: [x, height + (w.kind === 'Hub' ? 1.05 : 0.8), z], text: w.code, meta: fmt.percent(w.utilization, 0), dot: healthColor[w.health], strong: true }
  }), [data.warehouses])
  usePublishLabels(labels)

  useEffect(() => { controls.current?.setBoundary(PAN_BOUNDS) }, [])

  // Camera follows the selection; the overview preset restores the full network.
  useEffect(() => {
    const c = controls.current
    if (!c) return
    const smooth = !prefersReducedMotion()
    if (selection?.kind === 'warehouse') {
      const w = warehouses.get(selection.id)
      if (w) { const [x, z] = project(w.latitude, w.longitude); void c.setLookAt(x + 6.5, 7.5, z + 9, x, 0.6, z, smooth) }
    } else if (selection === null) {
      void c.setLookAt(...OVERVIEW, smooth)
    }
  }, [selection, warehouses, nonce])

  return (
    <>
      <color attach="background" args={[PALETTE.bg]} />
      <fog attach="fog" args={[PALETTE.bg, 75, 170]} />
      <StudioLights quality={quality} extent={36} />

      <HoloFloor radius={FLOOR_RADIUS} quality={quality} onClick={() => select(null)} />
      <Grid infiniteGrid={false} args={[92, 92]} cellSize={1} sectionSize={5} cellThickness={0.5} sectionThickness={1}
        cellColor="#2A1D24" sectionColor="#4A2433" fadeDistance={70} fadeStrength={1.4} position-y={0.008} />
      {quality === 'high' && <Sparkles count={70} scale={[70, 10, 70]} position-y={5} size={2.2} speed={0.18} opacity={0.35} color={PALETTE.pinkSoft} />}

      {layers.lanes && data.lanes.map(l => {
        const a = warehouses.get(l.originWarehouseId), b = warehouses.get(l.destinationWarehouseId)
        return a && b ? <LaneTube key={l.id} id={l.id} a={a} b={b} disrupted={l.isDisrupted} active={l.activeShipments > 0} /> : null
      })}

      {data.warehouses.map(w => <WarehouseNode key={w.id} w={w} quality={quality} />)}
      <ProposalGhosts3D warehouses={warehouses} />
      <PlanOverlay3D warehouses={warehouses} />

      {layers.shipments && route.length > 1 && (
        <Line points={route.map(([x, z]) => [x, 0.06, z] as [number, number, number])} color={PALETTE.lime} lineWidth={2.2} />
      )}

      {layers.shipments && data.shipments.map(sh => {
        const a = warehouses.get(sh.originWarehouseId), b = warehouses.get(sh.destinationWarehouseId)
        return a && b ? <Truck key={sh.id} shipment={sh} a={a} b={b} /> : null
      })}

      <SimFrameDriver />
      <AmbientDriver quality={quality} />
      <LabelProjector />
      <CameraControls ref={controls} makeDefault minDistance={6} maxDistance={MAX_DISTANCE} maxPolarAngle={MAX_POLAR} smoothTime={0.55}
        draggingSmoothTime={0.12} boundaryFriction={0.15} />
      <InitialCamera />
      <Effects quality={quality} />
    </>
  )
}

function InitialCamera() {
  const camera = useThree(st => st.camera)
  useEffect(() => { camera.position.set(OVERVIEW[0], OVERVIEW[1], OVERVIEW[2]); camera.lookAt(0, 0, 0) }, [camera])
  return null
}

function curveFor(a: WarehouseSummary, b: WarehouseSummary) {
  const pa = project(a.latitude, a.longitude), pb = project(b.latitude, b.longitude)
  const { mid, height } = arc(pa, pb)
  return new THREE.QuadraticBezierCurve3(new THREE.Vector3(pa[0], 0.2, pa[1]), new THREE.Vector3(mid[0], height, mid[1]), new THREE.Vector3(pb[0], 0.2, pb[1]))
}

const laneVertex = /* glsl */ `
  varying vec2 vUv;
  #include <fog_pars_vertex>
  void main() {
    vUv = uv;
    vec4 mvPosition = modelViewMatrix * vec4(position, 1.0);
    gl_Position = projectionMatrix * mvPosition;
    #include <fog_vertex>
  }`
// Light pulses travel from origin to destination; disrupted lanes are drawn broken.
const laneFragment = /* glsl */ `
  uniform float uTime; uniform vec3 uColor; uniform float uActive; uniform float uDisrupted; uniform float uEmphasis;
  varying vec2 vUv;
  #include <fog_pars_fragment>
  void main() {
    if (uDisrupted > 0.5 && fract(vUv.x * 28.0) < 0.45) discard;
    float pulse = smoothstep(0.82, 1.0, fract(vUv.x * 5.0 - uTime * 0.45)) * uActive;
    float rim = 0.55 + 0.45 * sin(vUv.y * 6.2831);
    float glow = 0.35 + 0.35 * uActive + uEmphasis + pulse * 2.6;
    gl_FragColor = vec4(uColor * glow * (0.7 + 0.3 * rim), clamp(0.45 + 0.35 * uActive + uEmphasis + pulse, 0.0, 1.0));
    #include <fog_fragment>
  }`

function LaneTube({ id, a, b, disrupted, active }: { id: string; a: WarehouseSummary; b: WarehouseSummary; disrupted: boolean; active: boolean }) {
  const curve = useMemo(() => curveFor(a, b), [a, b])
  const selected = useTwin(st => st.selection?.kind === 'lane' && st.selection.id === id)
  const hovered = useTwin(st => st.hovered === id)
  const { select, hover } = useTwin.getState()
  const color = disrupted ? healthColor.critical : selected ? PALETTE.lime : hovered ? PALETTE.pinkSoft : PALETTE.pink
  const material = useMemo(() => new THREE.ShaderMaterial({
    vertexShader: laneVertex, fragmentShader: laneFragment, transparent: true, depthWrite: false, toneMapped: false, fog: true,
    uniforms: THREE.UniformsUtils.merge([THREE.UniformsLib.fog, { uTime: { value: 0 }, uColor: { value: new THREE.Color() }, uActive: { value: 0 }, uDisrupted: { value: 0 }, uEmphasis: { value: 0 } }]),
  }), [])
  useEffect(() => () => material.dispose(), [material])
  material.uniforms.uColor.value.set(color)
  material.uniforms.uActive.value = active ? 1 : 0
  material.uniforms.uDisrupted.value = disrupted ? 1 : 0
  material.uniforms.uEmphasis.value = selected ? 0.6 : hovered ? 0.35 : 0
  useFrame(({ clock }) => { material.uniforms.uTime.value = clock.elapsedTime })

  return (
    <group>
      <mesh material={material}>
        <tubeGeometry args={[curve, 96, selected || hovered ? 0.07 : 0.05, 10, false]} />
      </mesh>
      {/* Generous invisible hit area so thin lanes are easy to pick */}
      <mesh onClick={e => { e.stopPropagation(); select({ kind: 'lane', id }) }}
        onPointerOver={e => { e.stopPropagation(); hover(id); document.body.style.cursor = 'pointer' }}
        onPointerOut={() => { hover(null); document.body.style.cursor = '' }}>
        <tubeGeometry args={[curve, 32, 0.35, 6, false]} />
        <meshBasicMaterial transparent opacity={0} depthWrite={false} colorWrite={false} />
      </mesh>
    </group>
  )
}

function WarehouseNode({ w, quality }: { w: WarehouseSummary; quality: 'high' | 'low' }) {
  const [x, z] = project(w.latitude, w.longitude)
  const { width, depth, height } = size(w)
  const fill = Math.max(0.04, Math.min(1, w.utilization))
  const selected = useTwin(st => st.selection?.kind === 'warehouse' && st.selection.id === w.id)
  const hovered = useTwin(st => st.hovered === w.id)
  const showRisk = useTwin(st => st.layers.risk)
  const { select, hover, enterWarehouse } = useTwin.getState()
  const hc = healthColor[w.health]
  const r = width * 1.05

  return (
    <group position={[x, 0, z]}>
      {showRisk && (
        <>
          <mesh rotation-x={-Math.PI / 2} position-y={0.012}>
            <ringGeometry args={[r, r + 0.12, 72]} />
            <meshBasicMaterial color={hc} transparent opacity={w.health === 'healthy' ? 0.5 : 0.95} toneMapped={false} />
          </mesh>
          {w.health !== 'healthy' && <PulseRing inner={r} outer={r + 0.08} color={hc} speed={w.health === 'critical' ? 1.6 : 0.9} />}
        </>
      )}
      {selected && (
        <>
          <mesh rotation-x={-Math.PI / 2} position-y={0.014}>
            <ringGeometry args={[r + 0.32, r + 0.38, 72]} />
            <meshBasicMaterial color={PALETTE.lime} toneMapped={false} />
          </mesh>
          <PulseRing inner={r + 0.32} outer={r + 0.4} color={PALETTE.lime} speed={0.6} base={0.6} />
        </>
      )}
      <group
        onClick={e => { e.stopPropagation(); select({ kind: 'warehouse', id: w.id }) }}
        onDoubleClick={e => { e.stopPropagation(); enterWarehouse(w.id) }}
        onPointerOver={e => { e.stopPropagation(); hover(w.id); document.body.style.cursor = 'pointer' }}
        onPointerOut={() => { hover(null); document.body.style.cursor = '' }}
        scale={hovered || selected ? 1.04 : 1}>
        <Building width={width} depth={depth} height={height} hub={w.kind === 'Hub'} fill={fill}
          fillColor={w.health === 'critical' ? healthColor.critical : PALETTE.pink} docks={w.dockCount} selected={selected} hovered={hovered} quality={quality} />
      </group>
    </group>
  )
}

/** Renders the on-demand canvas at ~30 fps while the simulation clock runs (smooth for vehicles, half the GPU cost of 60), idle otherwise. */
export function SimFrameDriver() {
  const running = useSimLive(st => st.state?.running ?? false)
  const isLive = useSimLive(st => st.state?.isLive ?? false)
  const invalidate = useThree(st => st.invalidate)
  useEffect(() => {
    invalidate()
    if (!running && !isLive) return
    // Real trucks cross the map over hours, so a live workspace only needs an occasional frame.
    const id = window.setInterval(() => invalidate(), running ? 33 : 5000)
    return () => window.clearInterval(id)
  }, [running, isLive, invalidate])
  return null
}

function Truck({ shipment, a, b }: { shipment: Shipment; a: WarehouseSummary; b: WarehouseSummary }) {
  const curve = useMemo(() => curveFor(a, b), [a, b])
  const group = useRef<THREE.Group>(null)
  const { gps } = shipment
  const place = (g: THREE.Group) => {
    if (gps) {
      // The real position, on the ground, facing the way it is driving (or its destination when it stands still).
      const [x, z] = project(gps.latitude, gps.longitude)
      const [bx, bz] = project(b.latitude, b.longitude)
      const h = gps.heading === null ? null : (gps.heading * Math.PI) / 180
      g.position.set(x, 0.05, z)
      g.rotation.set(0, h === null ? Math.atan2(bx - x, bz - z) : Math.atan2(Math.sin(h), -Math.cos(h)), 0)
      return
    }
    const t = truckT(shipment, liveProgress(shipment, readSimNow()))
    const tangent = curve.getTangent(t)
    g.position.copy(curve.getPoint(t))
    g.rotation.set(0, Math.atan2(tangent.x, tangent.z), 0)
    // Pitch with the arc so trucks climb and descend along the route.
    g.rotateX(-Math.asin(Math.max(-1, Math.min(1, tangent.y / tangent.length()))))
  }
  // Position from the interpolated simulation clock on every rendered frame.
  useFrame(() => { if (group.current) place(group.current) })
  const selected = useTwin(st => st.selection?.kind === 'shipment' && st.selection.id === shipment.id)
  const hovered = useTwin(st => st.hovered === shipment.id)
  const { select, hover } = useTwin.getState()
  const color = selected ? PALETTE.lime : shipmentColor(shipment.status)
  const scale = selected || hovered ? 1.4 : 1

  return (
    <group ref={g => { group.current = g; if (g) place(g) }} scale={scale}
      onClick={e => { e.stopPropagation(); select({ kind: 'shipment', id: shipment.id }) }}
      onPointerOver={e => { e.stopPropagation(); hover(shipment.id); document.body.style.cursor = 'pointer' }}
      onPointerOut={() => { hover(null); document.body.style.cursor = '' }}>
      {gps && (
        <mesh rotation-x={-Math.PI / 2} position-y={0.02}>
          <ringGeometry args={[0.8, 0.92, 48]} />
          <meshBasicMaterial color={gpsState(gps) === 'live' ? PALETTE.lime : PALETTE.muted} toneMapped={false} />
        </mesh>
      )}
      <TruckModel color={color} glow={shipment.status === 'Delayed' || selected ? 2.4 : 1} />
    </group>
  )
}
