import { useEffect } from 'react'
import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr'
import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { SimulationEvent, SimulationState } from '@/lib/types'
import { useSimLive } from './live'
import { applyDirectiveUpdate, directiveKeys } from '@/features/directives/api'
import type { DirectiveSummary, NetworkSnapshot, PositionUpdate, ProposalSummary } from '@/lib/types'
import type { LogisticsOverview } from '@/features/operations/api'
import { applyProposalUpdate, proposalKeys } from '@/features/approvals/api'

export const simKeys = {
  state: (w: string) => ['ws', w, 'simulation'] as const,
  events: (w: string) => ['ws', w, 'simulation-events'] as const,
}

/** Queries whose data changes as the simulated operation runs. */
const LIVE_DATA = new Set(['network', 'warehouse', 'overview', 'inventory', 'disruptions', 'procurement', 'logistics', 'finance'])
const REFRESH_EVERY_MS = 3000

export function invalidateLiveData(qc: QueryClient, w: string) {
  return qc.invalidateQueries({ predicate: q => q.queryKey[0] === 'ws' && q.queryKey[1] === w && LIVE_DATA.has(String(q.queryKey[2])) })
}

/**
 * Keeps the workspace's simulation clock live: loads the state, then subscribes to the workspace hub.
 * Data views are refreshed on a throttle while the clock runs; positions in between are interpolated client-side.
 */
export function useSimulationLink(workspaceId: string, canSeeEvents: boolean) {
  const qc = useQueryClient()
  const initial = useQuery({ queryKey: simKeys.state(workspaceId), queryFn: () => api<SimulationState>(ws(workspaceId, '/simulation')) })

  useEffect(() => { useSimLive.getState().reset(workspaceId) }, [workspaceId])
  useEffect(() => { if (initial.data) useSimLive.getState().setState(workspaceId, initial.data) }, [initial.data, workspaceId])

  useEffect(() => {
    const live = useSimLive.getState()
    let lastRefresh = 0
    let disposed = false

    const connection = new HubConnectionBuilder()
      // Negotiation is a POST, so it carries the same CSRF header as every other API call.
      .withUrl('/api/v1/hubs/workspace', { headers: { 'X-Metaspatial-Client': 'web' }, withCredentials: true })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      // Connection state is surfaced in the clock (Live / Reconnecting / Offline); keep the console quiet.
      .configureLogging(LogLevel.None)
      .build()

    const join = async () => {
      await connection.invoke<boolean>('JoinWorkspace', workspaceId)
      live.setLink('live')
      // Anything could have happened while disconnected.
      qc.invalidateQueries({ queryKey: simKeys.state(workspaceId) })
      if (canSeeEvents) qc.invalidateQueries({ queryKey: simKeys.events(workspaceId) })
      invalidateLiveData(qc, workspaceId)
      qc.invalidateQueries({ queryKey: directiveKeys.list(workspaceId) })
      qc.invalidateQueries({ queryKey: proposalKeys.all(workspaceId) })
    }

    connection.on('clock', (s: SimulationState) => {
      useSimLive.getState().setState(workspaceId, s)
      qc.setQueryData(simKeys.state(workspaceId), s)
      const now = performance.now()
      if (now - lastRefresh >= REFRESH_EVERY_MS) {
        lastRefresh = now
        invalidateLiveData(qc, workspaceId)
      }
    })
    connection.on('events', (events: SimulationEvent[]) => {
      useSimLive.getState().pushEvents(events)
      if (events.some(e => e.kind === 'ClockReset' || e.kind === 'CheckpointRestored' || e.kind === 'DisruptionStarted' || e.kind === 'DisruptionEnded')) {
        qc.invalidateQueries({ queryKey: simKeys.events(workspaceId) })
        invalidateLiveData(qc, workspaceId)
      }
    })
    // A truck's GPS position: patched in place, so the twin moves without refetching the network every few seconds.
    connection.on('position', (p: PositionUpdate) => {
      qc.setQueryData<NetworkSnapshot>(['ws', workspaceId, 'network'],
        d => d && { ...d, shipments: d.shipments.map(x => (x.id === p.shipmentId ? { ...x, gps: p.gps } : x)) })
      qc.setQueryData<LogisticsOverview>(['ws', workspaceId, 'logistics'],
        d => d && { ...d, openShipments: d.openShipments.map(x => (x.id === p.shipmentId ? { ...x, tracking: p.tracking } : x)) })
    })
    // Directive progress (sent only to members with agents.read).
    connection.on('directive', (d: DirectiveSummary) => applyDirectiveUpdate(qc, workspaceId, d))
    connection.on('proposal', (p: ProposalSummary) => applyProposalUpdate(qc, workspaceId, p))
    connection.onreconnecting(() => live.setLink('reconnecting'))
    connection.onreconnected(() => { join().catch(() => live.setLink('offline')) })
    connection.onclose(() => { if (!disposed) live.setLink('offline') })

    live.setLink('connecting')
    connection.start().then(join).catch(() => { if (!disposed) live.setLink('offline') })

    return () => {
      disposed = true
      if (connection.state !== HubConnectionState.Disconnected) void connection.stop()
    }
  }, [workspaceId, canSeeEvents, qc])
}

export const useSimulationEvents = (w: string, enabled: boolean) =>
  useQuery({ queryKey: simKeys.events(w), queryFn: () => api<SimulationEvent[]>(ws(w, '/simulation/events?limit=50')), enabled, staleTime: 30_000 })

export type SimAction = { action: 'play'; speed?: number } | { action: 'pause' } | { action: 'speed'; speed: number } | { action: 'step'; stepMinutes?: number } | { action: 'reset' }

export function useSimulationControl(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (body: SimAction) => api<SimulationState>(ws(w, '/simulation/control'), { method: 'POST', json: body }),
    onSuccess: (s, body) => {
      useSimLive.getState().setState(w, s)
      qc.setQueryData(simKeys.state(w), s)
      if (body.action === 'step' || body.action === 'reset') {
        invalidateLiveData(qc, w)
        qc.invalidateQueries({ queryKey: simKeys.events(w) })
      }
      qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] })
    },
  })
}
