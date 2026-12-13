import { useEffect, useState } from 'react'
import { create } from 'zustand'
import type { SimulationEvent, SimulationState } from '@/lib/types'

export type LinkStatus = 'connecting' | 'live' | 'reconnecting' | 'offline'

interface LiveState {
  workspaceId: string | null
  state: SimulationState | null
  /** performance.now() when `state` was received; used to interpolate the clock between pushes. */
  receivedAt: number
  link: LinkStatus
  /** Events pushed since the page loaded, newest first (bounded). */
  recent: SimulationEvent[]
  setState: (workspaceId: string, s: SimulationState) => void
  pushEvents: (events: SimulationEvent[]) => void
  setLink: (l: LinkStatus) => void
  reset: (workspaceId: string | null) => void
}

const MAX_RECENT = 60

export const useSimLive = create<LiveState>(set => ({
  workspaceId: null,
  state: null,
  receivedAt: 0,
  link: 'connecting',
  recent: [],
  setState: (workspaceId, s) => set(cur => (cur.workspaceId === workspaceId ? { state: s, receivedAt: performance.now() } : cur)),
  pushEvents: events => set(cur => {
    const seen = new Set(cur.recent.map(e => e.id))
    const fresh = events.filter(e => !seen.has(e.id)).sort((a, b) => b.occurredAt.localeCompare(a.occurredAt))
    // A reset clears history on the server; mirror that locally.
    const base = fresh.some(e => e.kind === 'ClockReset') ? [] : cur.recent
    return { recent: [...fresh, ...base].slice(0, MAX_RECENT) }
  }),
  setLink: link => set({ link }),
  reset: workspaceId => set({ workspaceId, state: null, receivedAt: 0, recent: [], link: 'connecting' }),
}))

/** Pushes arrive every second; never extrapolate further than this past the last one. */
const MAX_EXTRAPOLATION_MS = 2500

/** Current simulation time in epoch ms, interpolated between server pushes while running. */
export function simNowMs(s: SimulationState | null, receivedAt: number, now = performance.now()): number | null {
  if (!s) return null
  if (s.isLive) return Date.now()
  const base = Date.parse(s.simulationTime)
  if (!s.running) return base
  return base + Math.min(now - receivedAt, MAX_EXTRAPOLATION_MS) * s.speed
}

export const readSimNow = () => {
  const { state, receivedAt } = useSimLive.getState()
  return simNowMs(state, receivedAt)
}

export const SPEED_LABELS: Record<number, string> = { 60: '1 min/s', 600: '10 min/s', 3600: '1 h/s', 14400: '4 h/s' }
export const speedLabel = (speed: number) => SPEED_LABELS[speed] ?? `${speed}×`

/** Interpolated simulation time (epoch ms); re-renders every `intervalMs` while the clock runs. */
export function useSimNow(intervalMs = 250): number | null {
  const state = useSimLive(st => st.state)
  const receivedAt = useSimLive(st => st.receivedAt)
  const [, tick] = useState(0)
  useEffect(() => {
    if (!state?.running && !state?.isLive) return
    const id = window.setInterval(() => tick(n => n + 1), intervalMs)
    return () => window.clearInterval(id)
  }, [state?.running, state?.isLive, intervalMs])
  return simNowMs(state, receivedAt)
}
