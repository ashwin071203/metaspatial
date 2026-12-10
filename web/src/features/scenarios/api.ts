import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { Checkpoint, DisruptionSpec, LiveDisruption, ScenarioDetail, ScenarioSummary, SimulationState } from '@/lib/types'
import { invalidateLiveData, simKeys } from '@/features/simulation/useSimulationLink'
import { useSimLive } from '@/features/simulation/live'

export const scenarioKeys = {
  list: (w: string) => ['ws', w, 'scenarios'] as const,
  detail: (w: string, id: string) => ['ws', w, 'scenarios', id] as const,
  checkpoints: (w: string) => ['ws', w, 'checkpoints'] as const,
  disruptions: (w: string) => ['ws', w, 'disruptions'] as const,
}

export const CATEGORIES = ['Smartphones', 'Laptops', 'Televisions', 'Audio', 'Networking', 'Accessories', 'Appliances', 'Wearables'] as const

export const useScenarios = (w: string) =>
  useQuery({ queryKey: scenarioKeys.list(w), queryFn: () => api<ScenarioSummary[]>(ws(w, '/scenarios')), staleTime: 30_000 })

export const useScenario = (w: string, id: string | null) =>
  useQuery({ queryKey: scenarioKeys.detail(w, id ?? ''), queryFn: () => api<ScenarioDetail>(ws(w, `/scenarios/${id}`)), enabled: !!id, staleTime: Infinity })

export const useCheckpoints = (w: string) =>
  useQuery({ queryKey: scenarioKeys.checkpoints(w), queryFn: () => api<Checkpoint[]>(ws(w, '/checkpoints')), staleTime: 30_000 })

export const useLiveDisruptions = (w: string) =>
  useQuery({ queryKey: scenarioKeys.disruptions(w), queryFn: () => api<LiveDisruption[]>(ws(w, '/disruptions')), staleTime: 10_000 })

export interface ScenarioRequest { name: string; description: string | null; checkpointId: string | null; horizonDays: number; disruptions: DisruptionSpec[] }

export function useRunScenario(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (body: ScenarioRequest) => api<ScenarioDetail>(ws(w, '/scenarios'), { method: 'POST', json: body }),
    onSuccess: d => {
      qc.setQueryData(scenarioKeys.detail(w, d.scenario.id), d)
      void qc.invalidateQueries({ queryKey: scenarioKeys.list(w), exact: true })
    },
  })
}

/** Anything that changes the live simulation makes the twin, inventory and feeds stale. */
function useLiveSettle(w: string) {
  const qc = useQueryClient()
  return () => {
    void invalidateLiveData(qc, w)
    void qc.invalidateQueries({ queryKey: simKeys.events(w) })
    void qc.invalidateQueries({ queryKey: scenarioKeys.disruptions(w) })
    void qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] })
  }
}

export function useInjectScenario(w: string) {
  const settle = useLiveSettle(w)
  return useMutation({
    mutationFn: (id: string) => api<LiveDisruption[]>(ws(w, `/scenarios/${id}/inject`), { method: 'POST' }),
    onSuccess: settle,
  })
}

export function useInjectDisruptions(w: string) {
  const settle = useLiveSettle(w)
  return useMutation({
    mutationFn: (body: { disruptions: DisruptionSpec[]; note: string | null }) => api<LiveDisruption[]>(ws(w, '/disruptions'), { method: 'POST', json: body }),
    onSuccess: settle,
  })
}

export function useCancelDisruption(w: string) {
  const settle = useLiveSettle(w)
  return useMutation({
    mutationFn: (id: string) => api<LiveDisruption>(ws(w, `/disruptions/${id}/cancel`), { method: 'POST' }),
    onSuccess: settle,
  })
}

export function useCaptureCheckpoint(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (body: { name: string; note: string | null }) => api<Checkpoint>(ws(w, '/checkpoints'), { method: 'POST', json: body }),
    onSuccess: () => void qc.invalidateQueries({ queryKey: scenarioKeys.checkpoints(w) }),
  })
}

export function useRestoreCheckpoint(w: string) {
  const qc = useQueryClient()
  const settle = useLiveSettle(w)
  return useMutation({
    mutationFn: (id: string) => api<SimulationState>(ws(w, `/checkpoints/${id}/restore`), { method: 'POST' }),
    onSuccess: s => {
      useSimLive.getState().setState(w, s)
      qc.setQueryData(simKeys.state(w), s)
      settle()
    },
  })
}

export function useDeleteCheckpoint(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api<void>(ws(w, `/checkpoints/${id}`), { method: 'DELETE' }),
    onSuccess: () => void qc.invalidateQueries({ queryKey: scenarioKeys.checkpoints(w) }),
  })
}

export const reportUrl = (w: string, id: string) => `/api/v1${ws(w, `/scenarios/${id}/report.csv`)}`

/** Ready-made what-ifs; lane and site choices are filled in from the network. */
export const PRESETS: { key: string; title: string; blurb: string; build: (ctx: { hubId: string | null; laneId: string | null }) => DisruptionSpec[] }[] = [
  {
    key: 'festival', title: 'Festival rush', blurb: 'Smartphone and TV demand +80% for three days',
    build: () => [
      { kind: 'DemandSpike', laneId: null, warehouseId: null, category: 'Smartphones', percent: 80, startHours: 0, durationHours: 72 },
      { kind: 'DemandSpike', laneId: null, warehouseId: null, category: 'Televisions', percent: 80, startHours: 0, durationHours: 72 },
    ],
  },
  {
    key: 'monsoon', title: 'Highway washout', blurb: 'The lane to the most stretched DC closed for 72 hours',
    build: ({ laneId }) => [{ kind: 'LaneClosure', laneId, warehouseId: null, category: null, percent: null, startHours: 2, durationHours: 72 }],
  },
  {
    key: 'supplier', title: 'Supplier strike', blurb: 'No standing receipts at the hub for four days',
    build: ({ hubId }) => [{ kind: 'SupplierDelay', laneId: null, warehouseId: hubId, category: null, percent: null, startHours: 0, durationHours: 96 }],
  },
]
