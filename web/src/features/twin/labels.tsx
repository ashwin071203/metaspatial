import { useEffect, useMemo } from 'react'
import { useFrame, useThree } from '@react-three/fiber'
import * as THREE from 'three'
import { create } from 'zustand'
import { useTwin } from './store'
import s from './twin.module.css'

/**
 * Scene labels are plain DOM in a single overlay layer. Scenes publish label specs; one projector inside the
 * Canvas maps each 3D anchor to screen space on rendered frames only (works with frameloop="demand").
 */
export interface LabelSpec { id: string; position: [number, number, number]; text: string; meta?: string; dot: string; strong?: boolean }

export const useLabels = create<{ specs: LabelSpec[]; publish: (specs: LabelSpec[]) => void }>(set => ({
  specs: [],
  publish: specs => set({ specs }),
}))

const anchors = new Map<string, HTMLElement>()

/** Publishes a scene's labels while it is mounted. */
export function usePublishLabels(specs: LabelSpec[]) {
  const publish = useLabels(st => st.publish)
  useEffect(() => { publish(specs); return () => publish([]) }, [specs, publish])
}

export function LabelProjector() {
  const specs = useLabels(st => st.specs)
  const invalidate = useThree(st => st.invalidate)
  const v = useMemo(() => new THREE.Vector3(), [])
  useEffect(() => { invalidate() }, [specs, invalidate])
  useFrame(({ camera, size }) => {
    for (const spec of specs) {
      const el = anchors.get(spec.id)
      if (!el) continue
      v.set(spec.position[0], spec.position[1], spec.position[2]).project(camera)
      const onScreen = v.z < 1 && v.x > -1.1 && v.x < 1.1 && v.y > -1.1 && v.y < 1.1
      el.style.transform = `translate3d(${((v.x + 1) / 2) * size.width}px, ${((1 - v.y) / 2) * size.height}px, 0) translate(-50%, -100%)`
      el.style.opacity = onScreen ? '1' : '0'
    }
  })
  return null
}

export function LabelLayer() {
  const specs = useLabels(st => st.specs)
  const visible = useTwin(st => st.layers.labels)
  const selectedId = useTwin(st => st.selection?.id)
  if (!visible) return null
  return (
    <div className={s.labelLayer} aria-hidden>
      {specs.map(spec => (
        <div key={spec.id} className={s.labelAnchor} style={{ opacity: 0 }}
          ref={el => { if (el) anchors.set(spec.id, el); else anchors.delete(spec.id) }}>
          <div className={s.label3d} data-selected={selectedId === spec.id || undefined} data-strong={spec.strong || undefined}>
            <span className={s.labelDot} style={{ background: spec.dot }} />
            <span className={spec.strong ? 'mono' : undefined}>{spec.text}</span>
            {spec.meta && <span className={s.labelMeta}>{spec.meta}</span>}
          </div>
        </div>
      ))}
    </div>
  )
}
