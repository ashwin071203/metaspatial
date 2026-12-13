import { Suspense, useCallback, useEffect, useState } from 'react'
import { Link, useParams } from 'react-router'
import { Canvas, type RootState } from '@react-three/fiber'
import { AdaptiveDpr } from '@react-three/drei'
import { AnimatePresence, motion } from 'motion/react'
import { Box, ChevronLeft, Eye, Ghost, Globe2, Layers3, Map as MapIcon, RotateCcw, Tag, Truck } from 'lucide-react'
import { useNetwork, useOverview, useWarehouse } from '@/lib/queries'
import { errorMessage } from '@/lib/api'
import { useWorkspace } from '@/app/workspace'
import { P } from '@/lib/permissions'
import { Badge, Button, EmptyState, Segmented, Skeleton, Tip, cx } from '@/components/ui'
import { KpiStrip } from '@/features/overview/KpiStrip'
import { NetworkScene } from './NetworkScene'
import { WarehouseScene } from './WarehouseScene'
import { NetworkMap2D } from './NetworkMap2D'
import { LiveTicker } from './LiveTicker'
import { ContextPanel } from './ContextPanel'
import { useTwin, type Layers } from './store'
import { LabelLayer } from './labels'
import { PlanBanner } from './PlanOverlay'
import { GhostLegend } from './ProposalGhosts'
import s from './twin.module.css'

const LAYERS: { key: keyof Layers; label: string; icon: React.ReactNode }[] = [
  { key: 'labels', label: 'Labels', icon: <Tag size={13} /> },
  { key: 'lanes', label: 'Lanes', icon: <Layers3 size={13} /> },
  { key: 'shipments', label: 'Shipments', icon: <Truck size={13} /> },
  { key: 'risk', label: 'Risk', icon: <Eye size={13} /> },
  { key: 'proposals', label: 'Proposals', icon: <Ghost size={13} /> },
]

/**
 * Probed once per page load, and the probe's context is released at once. Browsers cap live WebGL contexts (about 16 in
 * Chrome) and drop the oldest when the cap is hit, which is the twin's own canvas; probing on every render did exactly that.
 */
let webglSupport: boolean | undefined
function webglAvailable() {
  if (webglSupport !== undefined) return webglSupport
  try {
    const ctx = document.createElement('canvas').getContext('webgl2') ?? document.createElement('canvas').getContext('webgl')
    webglSupport = !!ctx
    ctx?.getExtension('WEBGL_lose_context')?.loseContext()
  } catch { webglSupport = false }
  return webglSupport
}

export default function TwinPage() {
  const { workspaceId = '' } = useParams()
  const { can, ctx } = useWorkspace()
  const network = useNetwork(workspaceId)
  const overview = useOverview(workspaceId, can(P.overviewRead))
  const { view, setView, mode, interiorId, exitWarehouse, layers, toggleLayer, resetCamera } = useTwin()
  const interior = useWarehouse(workspaceId, mode === 'warehouse' ? interiorId : null)
  const gl = webglAvailable()
  // The GPU can drop the WebGL context (driver reset, too many contexts, sleep). Browsers usually restore it within a moment;
  // if not, offer to rebuild the canvas rather than leave an empty frame.
  const [canvasKey, setCanvasKey] = useState(0)
  const [glLost, setGlLost] = useState(false)
  const watchContext = useCallback((state: RootState) => {
    const el = state.gl.domElement
    let timer: number | undefined
    el.addEventListener('webglcontextlost', () => { timer = window.setTimeout(() => setGlLost(true), 2500) })
    el.addEventListener('webglcontextrestored', () => { window.clearTimeout(timer); setGlLost(false) })
  }, [])
  const reloadCanvas = () => { setGlLost(false); setCanvasKey(k => k + 1) }

  // Fresh selection when switching workspaces.
  useEffect(() => () => useTwin.setState({ selection: null, mode: 'network', interiorId: null }), [workspaceId])
  useEffect(() => { if (!gl) setView('2d') }, [gl, setView])

  if (network.error) return <EmptyState title="Could not load the network">{errorMessage(network.error)}</EmptyState>
  const data = network.data
  const interiorName = interior.data?.summary.name
  if (data && data.warehouses.length === 0)
    return (
      <div style={{ display: 'grid', placeItems: 'center', height: '100%', padding: 24 }}>
        <EmptyState icon={<Globe2 size={22} />} title="No sites yet"
          action={<Link to={`/w/${workspaceId}/master-data`}><Button variant="primary">Set up master data</Button></Link>}>
          The twin draws your network from the sites, lanes and stock recorded in this workspace. Add your sites under Master data (one by one or from a CSV file) and they appear here in 3D.
        </EmptyState>
      </div>
    )

  return (
    <div className={s.page}>
      <div className={s.stage}>
        {!data ? <Skeleton h="100%" style={{ borderRadius: 0 }} /> : view === '3d' && gl ? (
          <>
          <Canvas key={canvasKey} onCreated={watchContext} className={s.canvas} frameloop="demand" shadows dpr={[1, 2]} camera={{ fov: 40, near: 0.1, far: 400, position: [2, 38, 33] }}
            gl={{ antialias: true, powerPreference: 'high-performance' }} aria-label="3D supply chain twin">
            <AdaptiveDpr pixelated={false} />
            <Suspense fallback={null}>
              {mode === 'warehouse' && interior.data ? <WarehouseScene detail={interior.data} /> : <NetworkScene data={data} />}
            </Suspense>
          </Canvas>
          <LabelLayer />
          {glLost && (
            <div className={s.glLost} role="alert">
              <strong>The 3D view stopped drawing</strong>
              <span>The graphics card reset the view (this can happen after sleep, a driver update or with many tabs open). Your data is unaffected.</span>
              <div className={s.glLostActions}>
                <Button size="sm" variant="primary" icon={<RotateCcw size={13} />} onClick={reloadCanvas}>Reload 3D view</Button>
                <Button size="sm" variant="ghost" icon={<MapIcon size={13} />} onClick={() => { setGlLost(false); setView('2d') }}>Use 2D map</Button>
              </div>
            </div>
          )}
          </>
        ) : (
          <NetworkMap2D data={data} />
        )}

        {/* Toolbar */}
        <div className={s.toolbar}>
          <AnimatePresence mode="wait" initial={false}>
            {mode === 'warehouse' ? (
              <motion.div key="interior" className={s.toolGroup} initial={{ opacity: 0, y: -6 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -6 }}>
                <Button size="sm" icon={<ChevronLeft size={14} />} onClick={exitWarehouse}>Network</Button>
                <span className={s.toolTitle}>{interiorName ?? 'Loading site…'}</span>
              </motion.div>
            ) : (
              <motion.div key="network" className={s.toolGroup} initial={{ opacity: 0, y: -6 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -6 }}>
                <Segmented label="View mode" value={view} onChange={setView}
                  options={[{ value: '3d', label: '3D twin', icon: <Box size={13} /> }, { value: '2d', label: '2D map', icon: <MapIcon size={13} /> }]} />
                <Tip content="Reset camera to the full network"><Button size="sm" variant="ghost" iconOnly icon={<RotateCcw size={14} />} aria-label="Reset view" onClick={resetCamera} /></Tip>
              </motion.div>
            )}
          </AnimatePresence>
          <div className={s.toolGroup} role="group" aria-label="Layers">
            {LAYERS.filter(l => l.key !== 'proposals' || can(P.agentsRead)).map(l => (
              <button key={l.key} className={cx(s.layerBtn, layers[l.key] && s.layerOn)} aria-pressed={layers[l.key]} onClick={() => toggleLayer(l.key)}>
                {l.icon}<span className={s.layerText}>{l.label}</span>
              </button>
            ))}
          </div>
        </div>

        <PlanBanner />
        <GhostLegend />
        <LiveTicker />

        <div className={s.legend} aria-hidden>
          <span><i style={{ background: 'var(--success)' }} />Healthy</span>
          <span><i style={{ background: 'var(--warning)' }} />Warning</span>
          <span><i style={{ background: 'var(--danger)' }} />Critical</span>
          <span><i style={{ background: 'var(--accent-300)' }} />{ctx.isSimulated ? 'In transit' : 'In transit (estimated)'}</span>
          {!ctx.isSimulated && <span><i style={{ border: '2px solid var(--highlight-500)', borderRadius: '50%' }} />GPS position</span>}
          {ctx.isSimulated ? <Badge tone="live" dot>Simulated data</Badge> : <Badge tone="success" dot>Live data</Badge>}
        </div>

        {can(P.overviewRead) && (
          <div className={s.kpiDock}><KpiStrip kpis={overview.data?.kpis} loading={overview.isPending} /></div>
        )}
      </div>
      {data && <ContextPanel data={data} />}
    </div>
  )
}
