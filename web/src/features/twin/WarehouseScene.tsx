import { useLayoutEffect, useMemo, useRef } from 'react'
import { useThree } from '@react-three/fiber'
import { CameraControls, Edges, MeshReflectorMaterial } from '@react-three/drei'
import * as THREE from 'three'
import type { WarehouseDetail, Zone } from '@/lib/types'
import { fmt } from '@/lib/format'
import { CATEGORY_COLORS, PALETTE, healthColor } from './geo'
import { Effects, StudioLights, TruckModel } from './models'
import { useQuality } from './quality'
import { LabelProjector, usePublishLabels, type LabelSpec } from './labels'
import { useTwin } from './store'

const BAY_W = 1.1, BAY_D = 0.9, LEVEL_H = 0.55, LEVELS = 4, AISLE = 1.4

interface ZoneLayout { zone: Zone; x: number; z: number; w: number; d: number; bays: { x: number; z: number }[] }

/** Lays storage zones out as rack blocks behind the operational strip (inbound / staging / outbound) at the docks. */
function layout(detail: WarehouseDetail) {
  const storage = detail.zones.filter(z => z.kind === 'Storage')
  const ops = detail.zones.filter(z => z.kind !== 'Storage')
  const totalCap = storage.reduce((a, z) => a + z.capacityM3, 0) || 1
  const totalBays = Math.round(Math.min(220, Math.max(60, Math.sqrt(detail.summary.capacityM3) * 4)))

  const cols = 4
  const blockW = 7.2
  const perRow = 6
  // Racks stand in back-to-back pairs with an aisle between pairs.
  const rowOffset = (r: number) => { let z = 0; for (let k = 0; k < r; k++) z += k % 2 === 0 ? BAY_D + 0.05 : BAY_D + AISLE; return z }
  const sized = storage.map(zone => {
    const bays = Math.max(4, Math.round((zone.capacityM3 / totalCap) * totalBays))
    const rackRows = Math.ceil(bays / perRow)
    return { zone, bays, depth: rowOffset(rackRows - 1) + BAY_D }
  })
  // Masonry: each zone goes into whichever column is currently shallowest, so one large zone does not leave the rest of the floor empty.
  const colDepth = Array<number>(cols).fill(0)
  const zones: ZoneLayout[] = sized.map(({ zone, bays, depth }) => {
    const col = colDepth.indexOf(Math.min(...colDepth))
    const x0 = (col - (cols - 1) / 2) * (blockW + 1.2)
    const z0 = -2 - colDepth[col]
    colDepth[col] += depth + 2.2
    const positions: { x: number; z: number }[] = []
    for (let b = 0; b < bays; b++) {
      const r = Math.floor(b / perRow), c = b % perRow
      positions.push({ x: x0 - ((perRow - 1) * BAY_W) / 2 + c * BAY_W, z: z0 - rowOffset(r) })
    }
    return { zone, x: x0, z: z0 - depth / 2 + BAY_D / 2, w: blockW, d: depth + 0.6, bays: positions }
  })

  const floorW = cols * (blockW + 1.2) + 2
  const deepest = Math.min(0, ...zones.map(z => z.z - z.d / 2))
  const floorD = 5.5 - deepest + 1.5
  const opsZones = ops.map((zone, i) => ({ zone, x: (i - (ops.length - 1) / 2) * (floorW / Math.max(ops.length, 1)), z: 3.2, w: floorW / Math.max(ops.length, 1) - 1, d: 3.2 }))
  return { zones, opsZones, floorW, floorD, floorCenterZ: -floorD / 2 + 5.5 }
}

export function WarehouseScene({ detail }: { detail: WarehouseDetail }) {
  const controls = useRef<CameraControls>(null)
  const quality = useQuality()
  const L = useMemo(() => layout(detail), [detail])
  const YARD = Math.max(L.floorW, L.floorD) * 6 + 160
  const select = useTwin(st => st.select)
  const layers = useTwin(st => st.layers)

  const labels = useMemo<LabelSpec[]>(() => [
    ...L.zones.map(z => ({
      id: z.zone.id, position: [z.x, LEVELS * LEVEL_H + 0.5, z.z] as [number, number, number], text: z.zone.category ?? z.zone.name,
      meta: fmt.percent(z.zone.utilization, 0), dot: z.zone.atRiskCount ? healthColor.warning : CATEGORY_COLORS[z.zone.category ?? ''] ?? PALETTE.pink,
    })),
    ...L.opsZones.map(o => ({
      id: o.zone.id, position: [o.x, 0.4, o.z] as [number, number, number], text: o.zone.name, dot: opsColor(o.zone.kind),
    })),
  ], [L])
  usePublishLabels(labels)

  const camera = useThree(st => st.camera) as THREE.PerspectiveCamera
  const size = useThree(st => st.size)

  useLayoutEffect(() => {
    // Frame the floor plate + docks from a fixed oblique angle. Distance is derived from the camera's
    // field of view and the viewport aspect so the whole site fits on any screen.
    const c = controls.current
    if (!c) return
    const aspect = size.width / Math.max(1, size.height)
    const vHalf = THREE.MathUtils.degToRad(camera.fov) / 2
    const hHalf = Math.atan(Math.tan(vHalf) * aspect)
    const depth = L.floorD + 4 // include the dock apron
    const distance = Math.max((L.floorW / 2) / Math.tan(hHalf), (depth * 0.62) / Math.tan(vHalf)) * 1.08
    const target = new THREE.Vector3(0, 0, L.floorCenterZ + 2.5)
    const pos = new THREE.Vector3().setFromSphericalCoords(distance, 0.86, 0.28).add(target)
    void c.setLookAt(pos.x, pos.y, pos.z, target.x, target.y, target.z, false)
    // However far the user scrolls or drags, keep the building in view: zoom out to at most 1.6× the framing distance and
    // keep the look-at point over the floor and dock apron.
    c.maxDistance = distance * 1.6
    c.setBoundary(new THREE.Box3(
      new THREE.Vector3(-L.floorW / 2 + 1, 0, L.floorCenterZ - L.floorD / 2 + 2),
      new THREE.Vector3(L.floorW / 2 - 1, 3, L.floorCenterZ + L.floorD / 2 + 3)))
  }, [L, camera, size.width, size.height])

  return (
    <>
      <color attach="background" args={[PALETTE.bg]} />
      <fog attach="fog" args={[PALETTE.bg, 70, 160]} />
      <StudioLights quality={quality} extent={Math.max(L.floorW, L.floorD) * 0.7} />

      {/* Polished concrete floor */}
      <mesh rotation-x={-Math.PI / 2} position={[0, 0, L.floorCenterZ]} receiveShadow onClick={e => { e.stopPropagation(); select({ kind: 'warehouse', id: detail.summary.id }) }}>
        <planeGeometry args={[L.floorW, L.floorD]} />
        {quality === 'high'
          ? <MeshReflectorMaterial resolution={512} blur={[240, 80]} mixBlur={1} mixStrength={0.9} mirror={0.35} roughness={0.85} color="#1A1418" metalness={0.4} />
          : <meshStandardMaterial color="#1A1418" roughness={0.9} />}
      </mesh>
      {/* Outer yard: wide enough that its edge stays in the fog at the farthest zoom */}
      <mesh rotation-x={-Math.PI / 2} position={[0, -0.01, L.floorCenterZ + 3]} receiveShadow>
        <planeGeometry args={[YARD, YARD]} />
        <meshStandardMaterial color="#0F0B0E" roughness={1} />
      </mesh>
      <FloorMarkings L={L} />
      <Shell L={L} />

      {L.zones.map(z => <StorageZone key={z.zone.id} layout={z} warehouseId={detail.summary.id} showRisk={layers.risk} />)}
      {L.opsZones.map(o => <OpsZone key={o.zone.id} zone={o.zone} x={o.x} z={o.z} w={o.w} d={o.d} warehouseId={detail.summary.id} />)}
      <Docks detail={detail} floorW={L.floorW} />

      <LabelProjector />
      <CameraControls ref={controls} makeDefault minDistance={5} maxPolarAngle={Math.PI / 2.2} boundaryFriction={0.15} smoothTime={0.5} draggingSmoothTime={0.12} />
      <Effects quality={quality} />
    </>
  )
}

const opsColor = (kind: Zone['kind']) => (kind === 'Inbound' ? PALETTE.pink : kind === 'Outbound' ? PALETTE.lime : PALETTE.muted)

/** Low perimeter walls with steel columns; open above so the racks stay visible. */
function Shell({ L }: { L: ReturnType<typeof layout> }) {
  const columns = useRef<THREE.InstancedMesh>(null)
  const posts = useMemo(() => {
    const out: [number, number][] = []
    const hw = L.floorW / 2, z0 = L.floorCenterZ - L.floorD / 2, z1 = L.floorCenterZ + L.floorD / 2
    for (let x = -hw; x <= hw + 0.01; x += L.floorW / Math.max(2, Math.round(L.floorW / 4))) { out.push([x, z0]); out.push([x, z1]) }
    for (let z = z0; z <= z1 + 0.01; z += L.floorD / Math.max(2, Math.round(L.floorD / 4))) { out.push([-hw, z]); out.push([hw, z]) }
    return out
  }, [L])
  useLayoutEffect(() => {
    const m = new THREE.Matrix4()
    posts.forEach(([x, z], i) => { m.makeTranslation(x, 1.6, z); columns.current?.setMatrixAt(i, m) })
    if (columns.current) columns.current.instanceMatrix.needsUpdate = true
  }, [posts])
  const wall = (w: number, x: number, z: number, rot = 0) => (
    <mesh position={[x, 0.35, z]} rotation-y={rot} receiveShadow castShadow>
      <boxGeometry args={[w, 0.7, 0.12]} />
      <meshStandardMaterial color="#2A2127" metalness={0.4} roughness={0.6} />
    </mesh>
  )
  const back = L.floorCenterZ - L.floorD / 2
  return (
    <group>
      {wall(L.floorW, 0, back)}
      {wall(L.floorD, -L.floorW / 2, L.floorCenterZ, Math.PI / 2)}
      {wall(L.floorD, L.floorW / 2, L.floorCenterZ, Math.PI / 2)}
      <instancedMesh ref={columns} args={[undefined, undefined, posts.length]} castShadow>
        <boxGeometry args={[0.18, 3.2, 0.18]} />
        <meshStandardMaterial color="#3A2E35" metalness={0.75} roughness={0.3} />
      </instancedMesh>
      {/* Eaves line marking the roof edge, in the brand pink */}
      <mesh position={[0, 3.2, back]}>
        <boxGeometry args={[L.floorW, 0.04, 0.04]} />
        <meshBasicMaterial color={PALETTE.pink} toneMapped={false} />
      </mesh>
    </group>
  )
}

/** Painted lines: lime walkway along the rack fronts, pink safety line at the dock edge. */
function FloorMarkings({ L }: { L: ReturnType<typeof layout> }) {
  return (
    <group>
      <mesh rotation-x={-Math.PI / 2} position={[0, 0.006, 0.9]}>
        <planeGeometry args={[L.floorW - 1, 0.08]} />
        <meshBasicMaterial color={PALETTE.lime} transparent opacity={0.8} toneMapped={false} />
      </mesh>
      <mesh rotation-x={-Math.PI / 2} position={[0, 0.006, 1.2]}>
        <planeGeometry args={[L.floorW - 1, 0.08]} />
        <meshBasicMaterial color={PALETTE.lime} transparent opacity={0.8} toneMapped={false} />
      </mesh>
      <mesh rotation-x={-Math.PI / 2} position={[0, 0.006, 4.95]}>
        <planeGeometry args={[L.floorW - 0.5, 0.1]} />
        <meshBasicMaterial color={PALETTE.pink} toneMapped={false} />
      </mesh>
    </group>
  )
}

function StorageZone({ layout: Lz, warehouseId, showRisk }: { layout: ZoneLayout; warehouseId: string; showRisk: boolean }) {
  const uprights = useRef<THREE.InstancedMesh>(null)
  const beams = useRef<THREE.InstancedMesh>(null)
  const bases = useRef<THREE.InstancedMesh>(null)
  const loads = useRef<THREE.InstancedMesh>(null)
  const { zone, bays } = Lz
  const slots = bays.length * LEVELS
  const filled = Math.round(Math.min(1, zone.utilization) * slots)
  const selected = useTwin(st => st.selection?.kind === 'zone' && st.selection.id === zone.id)
  const hovered = useTwin(st => st.hovered === zone.id)
  const { select, hover } = useTwin.getState()
  const color = CATEGORY_COLORS[zone.category ?? ''] ?? PALETTE.pink
  const atRiskShare = zone.skuCount ? zone.atRiskCount / zone.skuCount : 0
  const rackH = LEVELS * LEVEL_H

  useLayoutEffect(() => {
    const m = new THREE.Matrix4()
    // Upright frames at both ends of every bay, front and back.
    let u = 0
    bays.forEach(b => {
      for (const dx of [-BAY_W / 2, BAY_W / 2]) for (const dz of [-BAY_D * 0.42, BAY_D * 0.42]) {
        m.makeTranslation(b.x + dx, rackH / 2, b.z + dz)
        uprights.current?.setMatrixAt(u++, m)
      }
    })
    if (uprights.current) uprights.current.instanceMatrix.needsUpdate = true
    // Two beams per level per bay.
    let k = 0
    bays.forEach(b => {
      for (let level = 0; level < LEVELS; level++) for (const dz of [-BAY_D * 0.42, BAY_D * 0.42]) {
        m.makeTranslation(b.x, level * LEVEL_H + 0.06, b.z + dz)
        beams.current?.setMatrixAt(k++, m)
      }
    })
    if (beams.current) beams.current.instanceMatrix.needsUpdate = true

    // Fill bottom levels first, bay by bay — reads like a real rack fill pattern.
    const c = new THREE.Color()
    let n = 0
    for (let level = 0; level < LEVELS && n < filled; level++) {
      for (let i = 0; i < bays.length && n < filled; i++, n++) {
        const b = bays[i]
        m.makeTranslation(b.x, level * LEVEL_H + 0.1, b.z)
        bases.current?.setMatrixAt(n, m)
        m.makeTranslation(b.x, level * LEVEL_H + 0.1 + 0.03 + LEVEL_H * 0.3, b.z)
        loads.current?.setMatrixAt(n, m)
        // Tint a share of pallets amber when the zone holds at-risk SKUs.
        const risky = showRisk && atRiskShare > 0 && (n * 7919) % 100 < atRiskShare * 100
        loads.current?.setColorAt(n, c.set(risky ? healthColor.warning : color))
      }
    }
    for (const r of [bases.current, loads.current]) {
      if (!r) continue
      r.count = filled
      r.instanceMatrix.needsUpdate = true
      if (r.instanceColor) r.instanceColor.needsUpdate = true
    }
  }, [bays, filled, color, atRiskShare, showRisk, rackH])

  const handlers = {
    onClick: (e: { stopPropagation: () => void }) => { e.stopPropagation(); select({ kind: 'zone', id: zone.id, warehouseId }) },
    onPointerOver: (e: { stopPropagation: () => void }) => { e.stopPropagation(); hover(zone.id); document.body.style.cursor = 'pointer' },
    onPointerOut: () => { hover(null); document.body.style.cursor = '' },
  }

  return (
    <group>
      <mesh rotation-x={-Math.PI / 2} position={[Lz.x, 0.008, Lz.z]}>
        <planeGeometry args={[Lz.w, Lz.d]} />
        <meshBasicMaterial color={selected ? PALETTE.lime : hovered ? PALETTE.pink : '#221A1F'} transparent opacity={selected ? 0.22 : hovered ? 0.2 : 0.85} />
      </mesh>
      {/* One pick volume per zone, so the thin rack parts are not the only targets */}
      <mesh position={[Lz.x, rackH / 2, Lz.z]} {...handlers}>
        <boxGeometry args={[Lz.w, rackH, Lz.d]} />
        <meshBasicMaterial transparent opacity={0} depthWrite={false} colorWrite={false} />
        {(selected || hovered) && <Edges color={selected ? PALETTE.lime : PALETTE.pinkSoft} />}
      </mesh>
      <instancedMesh ref={uprights} args={[undefined, undefined, bays.length * 4]} castShadow>
        <boxGeometry args={[0.05, rackH, 0.05]} />
        <meshStandardMaterial color="#5A4A54" metalness={0.8} roughness={0.3} />
      </instancedMesh>
      <instancedMesh ref={beams} args={[undefined, undefined, bays.length * LEVELS * 2]}>
        <boxGeometry args={[BAY_W, 0.06, 0.04]} />
        <meshStandardMaterial color={PALETTE.crimson} metalness={0.5} roughness={0.4} />
      </instancedMesh>
      <instancedMesh ref={bases} args={[undefined, undefined, slots]} castShadow>
        <boxGeometry args={[BAY_W * 0.82, 0.06, BAY_D * 0.74]} />
        <meshStandardMaterial color="#7A5A44" roughness={0.9} />
      </instancedMesh>
      <instancedMesh ref={loads} args={[undefined, undefined, slots]} castShadow>
        <boxGeometry args={[BAY_W * 0.76, LEVEL_H * 0.6, BAY_D * 0.68]} />
        <meshStandardMaterial roughness={0.65} metalness={0.05} />
      </instancedMesh>
    </group>
  )
}

function OpsZone({ zone, x, z, w, d, warehouseId }: { zone: Zone; x: number; z: number; w: number; d: number; warehouseId: string }) {
  const selected = useTwin(st => st.selection?.kind === 'zone' && st.selection.id === zone.id)
  const { select } = useTwin.getState()
  const color = opsColor(zone.kind)
  return (
    <group position={[x, 0, z]}>
      <mesh rotation-x={-Math.PI / 2} position-y={0.012} onClick={e => { e.stopPropagation(); select({ kind: 'zone', id: zone.id, warehouseId }) }}>
        <planeGeometry args={[w, d]} />
        <meshBasicMaterial color={color} transparent opacity={selected ? 0.32 : 0.12} />
      </mesh>
      {[-d / 2, d / 2].map(dz => (
        <mesh key={dz} rotation-x={-Math.PI / 2} position={[0, 0.014, dz]}>
          <planeGeometry args={[w, 0.05]} />
          <meshBasicMaterial color={color} toneMapped={false} />
        </mesh>
      ))}
    </group>
  )
}

function Docks({ detail, floorW }: { detail: WarehouseDetail; floorW: number }) {
  const count = detail.summary.dockCount
  const spacing = Math.min(2.2, (floorW - 2) / count)
  const parked = [...detail.vehiclesOnSite.map(v => ({ id: v.id, kind: 'vehicle' as const, label: v.registration, status: v.status })),
    ...detail.outbound.filter(s => s.status === 'Planned' || s.status === 'Loading').map(s => ({ id: s.id, kind: 'shipment' as const, label: s.number, status: s.status }))]
  const { select } = useTwin.getState()
  return (
    <group position={[0, 0, 5.4]}>
      {Array.from({ length: count }).map((_, i) => {
        const x = (i - (count - 1) / 2) * spacing
        const occupant = parked[i]
        return (
          <group key={i} position={[x, 0, 0]}>
            {/* Door, frame and dock light: lime when a vehicle is at the door */}
            <mesh position={[0, 0.9, -0.55]}>
              <boxGeometry args={[spacing * 0.72, 1.8, 0.06]} />
              <meshStandardMaterial color={occupant ? '#2A2127' : '#1A1418'} metalness={0.5} roughness={0.4} />
            </mesh>
            <mesh position={[0, 1.86, -0.52]}>
              <boxGeometry args={[spacing * 0.8, 0.08, 0.1]} />
              <meshStandardMaterial color="#3A2E35" metalness={0.7} roughness={0.3} />
            </mesh>
            <mesh position={[spacing * 0.3, 1.98, -0.48]}>
              <boxGeometry args={[0.1, 0.1, 0.04]} />
              <meshBasicMaterial color={occupant ? PALETTE.lime : PALETTE.crimson} toneMapped={false} />
            </mesh>
            <mesh rotation-x={-Math.PI / 2} position={[0, 0.01, 1.4]}>
              <planeGeometry args={[spacing * 0.75, 3]} />
              <meshBasicMaterial color={occupant ? PALETTE.lime : PALETTE.pink} transparent opacity={occupant ? 0.08 : 0.04} />
            </mesh>
            {occupant && (
              <group position={[0, 0, 1.55]} scale={2.3} onClick={e => { e.stopPropagation(); if (occupant.kind === 'shipment') select({ kind: 'shipment', id: occupant.id }) }}>
                <TruckModel color={occupant.kind === 'shipment' ? PALETTE.pink : PALETTE.pinkSoft} />
              </group>
            )}
          </group>
        )
      })}
    </group>
  )
}
