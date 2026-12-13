import { useCallback, useEffect, useRef, useState } from 'react'
import { api, ApiError, errorMessage } from '@/lib/api'

export interface DriverTrip {
  number: string; company: string; vehicleRegistration: string; fromName: string; toName: string; eta: string; linkExpiresAt: string
  retentionDays: number; sharing: boolean
}
interface Reading { latitude: number; longitude: number; accuracyM: number; speedKmh: number | null; heading: number | null; recordedAt: string }

const EVERY_MS = 15_000
const BATCH = 100
/** About four hours without signal; beyond that the oldest readings are dropped. */
const MAX_QUEUE = 1000
/** Same limit as the server: less precise than this is a guess, not a GPS position. */
const MAX_ACCURACY_M = 2000
const BLOCKED = 'Location is blocked for this page. Allow location for this site in your browser settings, then try again.'

// The token goes in a header, never in a URL, so it cannot end up in an access log.
export const driverApi = <T,>(token: string, path: string, json?: unknown) =>
  api<T>(`/tracking${path}`, { method: path === '/trip' ? 'GET' : 'POST', json, headers: { 'X-Tracking-Token': token } })

const orNull = (v: number | null) => (v === null || Number.isNaN(v) ? null : v)
// Stamped when the phone answers, not with the browser's own timestamp: a fix is at most 5 seconds old (maximumAge), and browsers
// repeat the old timestamp while the phone stands still, which would make a parked truck look like a lost signal.
const toReading = ({ coords }: GeolocationPosition): Reading => {
  const speed = orNull(coords.speed)
  return {
    latitude: coords.latitude, longitude: coords.longitude, accuracyM: coords.accuracy,
    speedKmh: speed === null ? null : speed * 3.6, heading: orNull(coords.heading), recordedAt: new Date().toISOString(),
  }
}

export interface SharingState {
  on: boolean
  busy: boolean
  /** When the server last took a position. */
  sentAt: string | null
  accuracyM: number | null
  /** Readings kept on the phone because there is no signal. */
  queued: number
  problem: string | null
  /** Set when the link stopped working (delivered, replaced or expired): sharing cannot continue. */
  ended: string | null
}

/** Reads the phone's GPS every 15 seconds while sharing is on and sends it, queueing readings while there is no signal. */
export function useDriverSharing(token: string) {
  const [state, setState] = useState<SharingState>({ on: false, busy: false, sentAt: null, accuracyM: null, queued: 0, problem: null, ended: null })
  const patch = useCallback((p: Partial<SharingState>) => setState(s => ({ ...s, ...p })), [])
  const queue = useRef<Reading[]>([])
  const sending = useRef(false)

  const flush = useCallback(async () => {
    if (sending.current) return
    sending.current = true
    try {
      while (queue.current.length > 0) {
        const batch = queue.current.slice(0, BATCH)
        const r = await driverApi<{ accepted: number }>(token, '/positions', { readings: batch })
        queue.current = queue.current.filter(x => !batch.includes(x))
        patch({ queued: queue.current.length, problem: null, ...(r.accepted > 0 ? { sentAt: new Date().toISOString() } : {}) })
      }
    } catch (e) {
      const status = e instanceof ApiError ? e.status : 0
      if (status === 404) { queue.current = []; patch({ on: false, queued: 0, ended: errorMessage(e) }) }
      else if (status === 422) { queue.current = []; patch({ on: false, queued: 0, problem: errorMessage(e) }) }
      else patch({ queued: queue.current.length, problem: 'No connection right now. Your position is saved and will be sent when the signal is back.' })
    } finally { sending.current = false }
  }, [token, patch])

  useEffect(() => {
    if (!state.on) return
    let stopped = false, reading = false, timer = 0
    let lock: WakeLockSentinel | null = null

    const read = () => {
      if (stopped || reading) return
      reading = true
      window.clearTimeout(timer)
      const next = () => { reading = false; if (!stopped) timer = window.setTimeout(read, EVERY_MS) }
      navigator.geolocation.getCurrentPosition(p => {
        next()
        if (stopped) return
        patch({ accuracyM: p.coords.accuracy })
        if (p.coords.accuracy > MAX_ACCURACY_M) {
          patch({ problem: 'Waiting for a GPS signal. Turn on precise location and keep the phone where it can see the sky.' })
          return
        }
        queue.current = [...queue.current, toReading(p)].slice(-MAX_QUEUE)
        void flush()
      }, err => {
        next()
        if (stopped) return
        if (err.code === err.PERMISSION_DENIED) patch({ on: false, problem: BLOCKED })
        else patch({ problem: 'Cannot find your position. Check that location is turned on; it will keep trying.' })
      }, { enableHighAccuracy: true, maximumAge: 5_000, timeout: 20_000 })
    }
    // Phones pause a page whose screen is off, so keep the screen on, and catch up as soon as the page is visible again.
    const wake = () => {
      if (document.visibilityState !== 'visible') return
      navigator.wakeLock?.request('screen').then(l => { if (stopped) void l.release(); else lock = l }).catch(() => {})
      read()
    }
    wake()
    document.addEventListener('visibilitychange', wake)
    return () => {
      stopped = true
      window.clearTimeout(timer)
      document.removeEventListener('visibilitychange', wake)
      void lock?.release().catch(() => {})
    }
  }, [state.on, flush, patch])

  const start = useCallback(async () => {
    if (!window.isSecureContext || !('geolocation' in navigator)) {
      patch({ problem: 'Your location cannot be shared from this address. The link must start with https://. Ask your dispatcher for help.' })
      return
    }
    patch({ busy: true, problem: null })
    try {
      // Ask for permission first: the dispatcher should only see "sharing" once the phone has agreed.
      await new Promise<void>((ok, fail) => navigator.geolocation.getCurrentPosition(() => ok(),
        e => (e.code === e.PERMISSION_DENIED ? fail(new Error(BLOCKED)) : ok()), { enableHighAccuracy: true, timeout: 20_000 }))
      await driverApi(token, '/start')
      patch({ on: true, busy: false })
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) patch({ busy: false, ended: errorMessage(e) })
      else patch({ busy: false, problem: errorMessage(e) })
    }
  }, [token, patch])

  const stop = useCallback(async () => {
    // Stop reading at once: stopping must never depend on having a signal.
    queue.current = []
    patch({ on: false, busy: true, queued: 0, problem: null })
    try {
      await driverApi(token, '/stop')
      patch({ busy: false })
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) patch({ busy: false, ended: errorMessage(e) })
      else patch({ busy: false, problem: 'Your phone has stopped sharing. There is no connection right now, so your dispatcher will see this as a lost signal.' })
    }
  }, [token, patch])

  return { state, start, stop }
}
