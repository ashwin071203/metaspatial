import { Component, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useFrame, useThree } from '@react-three/fiber'
import { Edges, Environment, Lightformer, MeshReflectorMaterial } from '@react-three/drei'
import { Bloom, EffectComposer, Vignette } from '@react-three/postprocessing'
import * as THREE from 'three'
import { PALETTE } from './geo'
import { prefersReducedMotion, type Quality } from './quality'

// ── Procedural textures (generated once, no downloads) ──────────────────────────────────────────────────

let cladding: THREE.CanvasTexture | null = null
/** Vertical ribbed metal cladding, tinted by the material colour. */
function claddingTexture() {
  if (cladding) return cladding
  const c = document.createElement('canvas')
  c.width = 64; c.height = 8
  const g = c.getContext('2d')!
  for (let x = 0; x < 64; x += 8) {
    g.fillStyle = '#d8d8d8'; g.fillRect(x, 0, 5, 8)
    g.fillStyle = '#9a9a9a'; g.fillRect(x + 5, 0, 2, 8)
    g.fillStyle = '#ffffff'; g.fillRect(x + 7, 0, 1, 8)
  }
  cladding = new THREE.CanvasTexture(c)
  cladding.wrapS = cladding.wrapT = THREE.RepeatWrapping
  cladding.colorSpace = THREE.SRGBColorSpace
  return cladding
}

let windows: THREE.CanvasTexture | null = null
/** Office glazing: a grid of panes, some lit, used as an emissive map. */
function windowTexture() {
  if (windows) return windows
  const c = document.createElement('canvas')
  c.width = 64; c.height = 64
  const g = c.getContext('2d')!
  g.fillStyle = '#000'; g.fillRect(0, 0, 64, 64)
  let seed = 7
  for (let y = 4; y < 64; y += 12) for (let x = 3; x < 64; x += 10) {
    seed = (seed * 9301 + 49297) % 233280
    const lit = seed / 233280 > 0.35
    g.fillStyle = lit ? '#ffe3ec' : '#2a1820'
    g.fillRect(x, y, 7, 7)
  }
  windows = new THREE.CanvasTexture(c)
  windows.colorSpace = THREE.SRGBColorSpace
  return windows
}

// ── Building ────────────────────────────────────────────────────────────────────────────────────────────

export interface BuildingProps {
  width: number; depth: number; height: number; hub: boolean
  /** 0–1 share of capacity in use, shown in the gauge. */
  fill: number; fillColor: string
  docks: number; selected: boolean; hovered: boolean; quality: Quality
}

/** A distribution building: clad hall, roof (sawtooth on the hub), dock doors with canopy, office block and a stock gauge. */
export function Building({ width: w, depth: d, height: h, hub, fill, fillColor, docks, selected, hovered, quality }: BuildingProps) {
  const clad = useMemo(() => {
    const t = claddingTexture().clone()
    t.needsUpdate = true
    t.repeat.set(Math.max(2, Math.round(w * 3)), 1)
    return t
  }, [w])
  const shadows = quality === 'high'
  const doorCount = Math.max(2, Math.min(6, docks))
  const doorSpan = (w * 0.78) / doorCount
  const ow = w * 0.26, oh = h * 1.18, od = d * 0.5
  const gaugeH = h * 1.3

  return (
    <group>
      {/* Apron slab */}
      <mesh position={[0, 0.03, d * 0.18]} receiveShadow>
        <boxGeometry args={[w * 1.55, 0.06, d * 1.75]} />
        <meshStandardMaterial color="#1E171C" roughness={0.92} metalness={0.05} />
      </mesh>
      {/* Yard markings in front of the docks */}
      {Array.from({ length: doorCount + 1 }).map((_, i) => (
        <mesh key={i} rotation-x={-Math.PI / 2} position={[-w * 0.39 + i * doorSpan, 0.065, d / 2 + 0.42]}>
          <planeGeometry args={[0.018, 0.6]} />
          <meshBasicMaterial color={PALETTE.limeSoft} transparent opacity={0.55} toneMapped={false} />
        </mesh>
      ))}

      {/* Main hall */}
      <mesh position-y={h / 2 + 0.06} castShadow={shadows} receiveShadow={shadows}>
        <boxGeometry args={[w, h, d]} />
        <meshStandardMaterial map={clad} color={hovered || selected ? '#4A3A44' : '#3A2E36'} metalness={0.55} roughness={0.42}
          emissive={PALETTE.crimsonDeep} emissiveIntensity={hovered ? 0.35 : 0.12} />
        {(selected || hovered) && <Edges color={selected ? PALETTE.lime : PALETTE.pinkSoft} threshold={15} />}
      </mesh>
      {/* Plinth band */}
      <mesh position-y={0.16}>
        <boxGeometry args={[w * 1.006, 0.2, d * 1.006]} />
        <meshStandardMaterial color="#120D10" roughness={0.8} />
      </mesh>

      {hub ? <SawtoothRoof w={w} d={d} y={h + 0.06} shadows={shadows} /> : <FlatRoof w={w} d={d} y={h + 0.06} shadows={shadows} />}

      {/* Roofline light strip (brand) */}
      <mesh position={[0, h + 0.07, d / 2 + 0.005]}>
        <boxGeometry args={[w * 1.01, 0.028, 0.03]} />
        <meshBasicMaterial color={PALETTE.pink} toneMapped={false} />
      </mesh>

      {/* Dock doors, canopy and dock lights on the yard side */}
      <mesh position={[0, h * 0.62 + 0.06, d / 2 + 0.13]} castShadow={shadows}>
        <boxGeometry args={[w * 0.86, 0.035, 0.28]} />
        <meshStandardMaterial color="#2C2329" metalness={0.6} roughness={0.35} />
      </mesh>
      {Array.from({ length: doorCount }).map((_, i) => {
        const x = -w * 0.39 + doorSpan * (i + 0.5)
        return (
          <group key={i} position={[x, 0.06, d / 2 + 0.006]}>
            <mesh position-y={h * 0.27}>
              <boxGeometry args={[doorSpan * 0.72, h * 0.54, 0.02]} />
              <meshStandardMaterial color="#141013" metalness={0.4} roughness={0.5} />
            </mesh>
            <mesh position={[0, h * 0.58, 0.02]}>
              <boxGeometry args={[doorSpan * 0.18, 0.03, 0.02]} />
              <meshBasicMaterial color={PALETTE.lime} toneMapped={false} />
            </mesh>
          </group>
        )
      })}

      {/* Office block with lit glazing */}
      <group position={[-w / 2 - ow / 2 + 0.02, 0.06, d / 2 - od / 2]}>
        <mesh position-y={oh / 2} castShadow={shadows}>
          <boxGeometry args={[ow, oh, od]} />
          <meshStandardMaterial color="#1A1418" metalness={0.75} roughness={0.15} emissive="#ffffff" emissiveMap={windowTexture()} emissiveIntensity={0.55} />
        </mesh>
        <mesh position-y={oh + 0.025}>
          <boxGeometry args={[ow * 1.04, 0.05, od * 1.04]} />
          <meshBasicMaterial color={PALETTE.crimson} toneMapped={false} />
        </mesh>
      </group>

      {/* Stock gauge: a glass column filled to the site's real utilization */}
      <group position={[w / 2 + 0.34, 0.06, d / 2 - 0.25]}>
        <mesh position-y={0.03}>
          <cylinderGeometry args={[0.22, 0.24, 0.06, 24]} />
          <meshStandardMaterial color="#241C21" metalness={0.6} roughness={0.4} />
        </mesh>
        <mesh position-y={gaugeH / 2 + 0.06}>
          <cylinderGeometry args={[0.16, 0.16, gaugeH, 24, 1, true]} />
          <meshStandardMaterial color={PALETTE.pinkPale} transparent opacity={0.14} roughness={0.05} metalness={0.2} side={THREE.DoubleSide} depthWrite={false} />
        </mesh>
        <mesh position-y={(gaugeH * fill) / 2 + 0.06}>
          <cylinderGeometry args={[0.12, 0.12, Math.max(0.02, gaugeH * fill), 20]} />
          <meshStandardMaterial color={fillColor} emissive={fillColor} emissiveIntensity={1.4} toneMapped={false} />
        </mesh>
        <mesh position-y={gaugeH + 0.08}>
          <cylinderGeometry args={[0.18, 0.18, 0.04, 24]} />
          <meshStandardMaterial color="#2C2329" metalness={0.7} roughness={0.3} />
        </mesh>
      </group>
    </group>
  )
}

function SawtoothRoof({ w, d, y, shadows }: { w: number; d: number; y: number; shadows: boolean }) {
  const teeth = Math.max(3, Math.round(w / 0.62))
  const toothH = 0.3
  const geometry = useMemo(() => {
    const s = w / teeth
    const shape = new THREE.Shape()
    shape.moveTo(-w / 2, 0)
    for (let i = 0; i < teeth; i++) {
      const x0 = -w / 2 + i * s
      shape.lineTo(x0, toothH)
      shape.lineTo(x0 + s, 0)
    }
    shape.lineTo(-w / 2, 0)
    const g = new THREE.ExtrudeGeometry(shape, { depth: d * 0.96, bevelEnabled: false })
    g.translate(0, 0, -d * 0.48)
    return g
  }, [w, d, teeth])
  return (
    <group position-y={y}>
      <mesh geometry={geometry} castShadow={shadows}>
        <meshStandardMaterial color="#2E252B" metalness={0.65} roughness={0.35} />
      </mesh>
      {/* North-light glazing on each vertical face */}
      {Array.from({ length: teeth }).map((_, i) => (
        <mesh key={i} position={[-w / 2 + (i * w) / teeth + 0.012, toothH / 2, 0]}>
          <boxGeometry args={[0.012, toothH * 0.78, d * 0.9]} />
          <meshBasicMaterial color={PALETTE.pinkPale} transparent opacity={0.7} toneMapped={false} />
        </mesh>
      ))}
    </group>
  )
}

function FlatRoof({ w, d, y, shadows }: { w: number; d: number; y: number; shadows: boolean }) {
  return (
    <group position-y={y}>
      <mesh position-y={0.03} castShadow={shadows}>
        <boxGeometry args={[w * 1.02, 0.06, d * 1.02]} />
        <meshStandardMaterial color="#2A2227" metalness={0.5} roughness={0.5} />
      </mesh>
      {[-0.28, 0, 0.28].map(f => (
        <mesh key={f} position={[f * w, 0.065, 0]}>
          <boxGeometry args={[w * 0.12, 0.02, d * 0.7]} />
          <meshBasicMaterial color={PALETTE.pinkPale} transparent opacity={0.55} toneMapped={false} />
        </mesh>
      ))}
      {/* Rooftop plant */}
      {[[-0.32, -0.25], [0.3, -0.22]].map(([fx, fz]) => (
        <group key={fx} position={[fx * w, 0.06, fz * d]}>
          <mesh position-y={0.09} castShadow={shadows}>
            <boxGeometry args={[w * 0.16, 0.18, d * 0.2]} />
            <meshStandardMaterial color="#4A3E45" metalness={0.7} roughness={0.3} />
          </mesh>
          <mesh position-y={0.19}>
            <cylinderGeometry args={[w * 0.04, w * 0.04, 0.02, 16]} />
            <meshStandardMaterial color="#120D10" />
          </mesh>
        </group>
      ))}
    </group>
  )
}

// ── Truck ───────────────────────────────────────────────────────────────────────────────────────────────

const wheelPositions: [number, number, number][] = [
  [-0.2, 0.075, 0.36], [0.2, 0.075, 0.36], [-0.2, 0.075, -0.2], [0.2, 0.075, -0.2], [-0.2, 0.075, -0.38], [0.2, 0.075, -0.38],
]

/** Tractor and box trailer, facing +z: cab in the status colour, branded trailer, head and tail lights. */
export function TruckModel({ color, glow = 1 }: { color: string; glow?: number }) {
  return (
    <group>
      {/* Chassis */}
      <mesh position={[0, 0.1, 0]}>
        <boxGeometry args={[0.34, 0.06, 1.08]} />
        <meshStandardMaterial color="#141013" metalness={0.6} roughness={0.5} />
      </mesh>
      {/* Trailer */}
      <mesh position={[0, 0.34, -0.14]} castShadow>
        <boxGeometry args={[0.42, 0.4, 0.78]} />
        <meshStandardMaterial color="#EFE7EB" metalness={0.25} roughness={0.38} />
      </mesh>
      {[-0.212, 0.212].map(x => (
        <mesh key={x} position={[x, 0.3, -0.14]}>
          <boxGeometry args={[0.004, 0.06, 0.72]} />
          <meshBasicMaterial color={PALETTE.pink} toneMapped={false} />
        </mesh>
      ))}
      {/* Cab */}
      <mesh position={[0, 0.27, 0.4]} castShadow>
        <boxGeometry args={[0.4, 0.32, 0.26]} />
        <meshStandardMaterial color={color} metalness={0.45} roughness={0.3} emissive={color} emissiveIntensity={0.25 * glow} />
      </mesh>
      <mesh position={[0, 0.33, 0.532]}>
        <boxGeometry args={[0.34, 0.12, 0.006]} />
        <meshStandardMaterial color="#0B0809" metalness={0.9} roughness={0.05} />
      </mesh>
      {/* Lights */}
      {[-0.14, 0.14].map(x => (
        <mesh key={`h${x}`} position={[x, 0.17, 0.535]}>
          <boxGeometry args={[0.07, 0.035, 0.006]} />
          <meshBasicMaterial color="#FFF4E0" toneMapped={false} />
        </mesh>
      ))}
      {[-0.17, 0.17].map(x => (
        <mesh key={`t${x}`} position={[x, 0.2, -0.535]}>
          <boxGeometry args={[0.05, 0.03, 0.006]} />
          <meshBasicMaterial color={PALETTE.crimson} toneMapped={false} />
        </mesh>
      ))}
      {/* Wheels */}
      {wheelPositions.map((p, i) => (
        <mesh key={i} position={p} rotation-z={Math.PI / 2}>
          <cylinderGeometry args={[0.075, 0.075, 0.06, 14]} />
          <meshStandardMaterial color="#0C0A0B" roughness={0.9} />
        </mesh>
      ))}
    </group>
  )
}

// ── Stage: lights, floor, effects, frame driver ─────────────────────────────────────────────────────────

/** Key light with soft shadows, crimson rim, pink sky fill and (high quality) studio reflections. */
export function StudioLights({ quality, extent = 40 }: { quality: Quality; extent?: number }) {
  const high = quality === 'high'
  return (
    <>
      <hemisphereLight args={[PALETTE.pinkPale, PALETTE.bg, 0.45]} />
      <ambientLight intensity={0.18} />
      <directionalLight position={[18, 32, 14]} intensity={1.7} color="#FFF1F4" castShadow={high}
        shadow-mapSize={[2048, 2048]} shadow-bias={-0.0004} shadow-normalBias={0.02}
        shadow-camera-left={-extent} shadow-camera-right={extent} shadow-camera-top={extent} shadow-camera-bottom={-extent} shadow-camera-far={120} />
      <directionalLight position={[-26, 14, -22]} intensity={0.9} color={PALETTE.crimson} />
      <directionalLight position={[10, 6, -30]} intensity={0.35} color={PALETTE.lime} />
      {high && (
        <Environment resolution={256} frames={1}>
          <Lightformer form="rect" intensity={2.2} color="#FFE6EE" position={[0, 12, 0]} rotation-x={Math.PI / 2} scale={[30, 10, 1]} />
          <Lightformer form="rect" intensity={1.6} color={PALETTE.pink} position={[-14, 4, 6]} rotation-y={Math.PI / 2} scale={[20, 4, 1]} />
          <Lightformer form="rect" intensity={1.1} color={PALETTE.crimson} position={[14, 3, -8]} rotation-y={-Math.PI / 2} scale={[20, 3, 1]} />
          <Lightformer form="ring" intensity={0.8} color={PALETTE.lime} position={[0, 6, -18]} scale={6} />
        </Environment>
      )}
    </>
  )
}

/** A glossy holo-table floor with a crimson rim; plain matte on low quality. */
export function HoloFloor({ radius, onClick, quality }: { radius: number; onClick?: () => void; quality: Quality }) {
  return (
    <group>
      <mesh rotation-x={-Math.PI / 2} position-y={-0.02} receiveShadow onClick={e => { e.stopPropagation(); onClick?.() }}>
        <circleGeometry args={[radius, 96]} />
        {quality === 'high'
          ? <MeshReflectorMaterial resolution={512} blur={[320, 90]} mixBlur={1} mixStrength={1.6} mirror={0.55} roughness={0.9} depthScale={0.6}
              minDepthThreshold={0.4} maxDepthThreshold={1.2} color={PALETTE.floor} metalness={0.6} />
          : <meshStandardMaterial color={PALETTE.floor} roughness={0.95} />}
      </mesh>
      <mesh rotation-x={-Math.PI / 2} position-y={0.005}>
        <ringGeometry args={[radius - 0.25, radius, 128]} />
        <meshBasicMaterial color={PALETTE.crimson} toneMapped={false} transparent opacity={0.9} />
      </mesh>
      <mesh rotation-x={-Math.PI / 2} position-y={0.004}>
        <ringGeometry args={[radius - 1.6, radius - 1.5, 128]} />
        <meshBasicMaterial color={PALETTE.pink} transparent opacity={0.25} toneMapped={false} />
      </mesh>
      {/* Bevelled plinth under the table */}
      <mesh position-y={-0.6}>
        <cylinderGeometry args={[radius, radius * 0.97, 1.15, 96, 1, true]} />
        <meshStandardMaterial color="#160F13" metalness={0.7} roughness={0.35} side={THREE.DoubleSide} />
      </mesh>
    </group>
  )
}

/** True while the canvas's WebGL context is usable; follows the browser's context-lost and context-restored events. */
const contextUsable = (gl: THREE.WebGLRenderer) => { const ctx = gl.getContext(); return !ctx.isContextLost() && ctx.getContextAttributes() !== null }

function useContextAlive() {
  const gl = useThree(s => s.gl)
  const [alive, setAlive] = useState(() => contextUsable(gl))
  useEffect(() => {
    const canvas = gl.domElement
    const lost = () => setAlive(false)
    // Restoration is asynchronous inside three.js; re-check on the next frame.
    const restored = () => requestAnimationFrame(() => setAlive(contextUsable(gl)))
    canvas.addEventListener('webglcontextlost', lost)
    canvas.addEventListener('webglcontextrestored', restored)
    return () => { canvas.removeEventListener('webglcontextlost', lost); canvas.removeEventListener('webglcontextrestored', restored) }
  }, [gl])
  return alive
}

/**
 * Post-processing is decoration. If it fails (for example the GPU drops the context while views switch), log it and render the
 * scene without it rather than taking the whole page down.
 */
class EffectsBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }
  static getDerivedStateFromError() { return { failed: true } }
  componentDidCatch(error: unknown) { console.warn('3D effects disabled after an error:', error) }
  render() { return this.state.failed ? null : this.props.children }
}

/** Bloom on lit edges, gauges and lights, plus a vignette. Skipped on low quality and while the GPU context is lost. */
export function Effects({ quality }: { quality: Quality }) {
  const alive = useContextAlive()
  if (quality !== 'high' || !alive) return null
  return (
    <EffectsBoundary>
      <EffectComposer multisampling={4}>
        <Bloom mipmapBlur intensity={0.9} luminanceThreshold={0.62} luminanceSmoothing={0.18} radius={0.7} />
        <Vignette offset={0.26} darkness={0.75} />
      </EffectComposer>
    </EffectsBoundary>
  )
}

/**
 * Keeps ambient motion (flowing lanes, pulsing alerts) running at display rate on capable machines while the page is
 * visible; elsewhere the canvas renders on demand. Respects reduced-motion.
 */
export function AmbientDriver({ quality }: { quality: Quality }) {
  const invalidate = useThree(st => st.invalidate)
  useEffect(() => {
    if (quality !== 'high' || prefersReducedMotion()) return
    let id = 0
    const loop = () => { if (document.visibilityState === 'visible') invalidate(); id = requestAnimationFrame(loop) }
    id = requestAnimationFrame(loop)
    return () => cancelAnimationFrame(id)
  }, [quality, invalidate])
  return null
}

/** A ground ring that pulses outward; used for sites needing attention and for the selection. */
export function PulseRing({ inner, outer, color, speed = 1, base = 0.75 }: { inner: number; outer: number; color: string; speed?: number; base?: number }) {
  const ref = useRef<THREE.Mesh>(null)
  const mat = useRef<THREE.MeshBasicMaterial>(null)
  useFrame(({ clock }) => {
    if (!ref.current || !mat.current) return
    const t = (clock.elapsedTime * 0.55 * speed) % 1
    ref.current.scale.setScalar(1 + t * 0.45)
    mat.current.opacity = base * (1 - t)
  })
  return (
    <mesh ref={ref} rotation-x={-Math.PI / 2} position-y={0.02}>
      <ringGeometry args={[inner, outer, 64]} />
      <meshBasicMaterial ref={mat} color={color} transparent opacity={base} toneMapped={false} depthWrite={false} />
    </mesh>
  )
}
