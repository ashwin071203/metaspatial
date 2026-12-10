import { useMemo } from 'react'
import { useThree } from '@react-three/fiber'
import type * as THREE from 'three'

export type Quality = 'high' | 'low'

/**
 * Full effects (reflections, soft shadows, bloom, ambient motion) on real GPUs; a lighter scene on software
 * renderers and small screens, where those effects cost more than they add. `localStorage['twin-quality']`
 * ('high' | 'low') overrides the choice, for checking either path on any machine.
 */
export function detectQuality(gl: THREE.WebGLRenderer): Quality {
  const forced = typeof localStorage !== 'undefined' ? localStorage.getItem('twin-quality') : null
  if (forced === 'high' || forced === 'low') return forced
  try {
    const ctx = gl.getContext()
    const ext = ctx.getExtension('WEBGL_debug_renderer_info')
    const renderer = ext ? String(ctx.getParameter(ext.UNMASKED_RENDERER_WEBGL)) : ''
    if (/swiftshader|llvmpipe|software|basic render/i.test(renderer)) return 'low'
  } catch { /* unknown renderer: fall through */ }
  if (window.matchMedia?.('(max-width: 640px)').matches) return 'low'
  return 'high'
}

export function useQuality(): Quality {
  const gl = useThree(st => st.gl)
  return useMemo(() => detectQuality(gl), [gl])
}

export const prefersReducedMotion = () => window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false
