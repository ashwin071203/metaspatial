import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { PlanOption, ProposalDetail, ProposalSummary } from '@/lib/types'

// ── Types (mirror Metaspatial.Contracts.Intelligence) ────────────────────────────────────────────────────

export type RunStatus = 'Queued' | 'Running' | 'Completed' | 'Failed'
export interface ForecastRunSummary {
  id: string; number: string; status: RunStatus; horizonDays: number; scope: string; forcedModel: string | null; positionsInScope: number
  positionsForecast: number; positionsSkipped: number; atRisk: number; requestedBy: string; createdAt: string; completedAt: string | null; error: string | null
}
export interface ForecastRow {
  id: string; warehouseId: string; warehouseCode: string; productId: string; sku: string; productName: string; category: string; model: string
  modelLabel: string; wape: number | null; movingAverageWape: number | null; historyDays: number; forecastUnits: number; forecastUpperUnits: number | null
  available: number; inbound: number; safetyStock: number; stockoutDay: number | null; stockoutDayHigh: number | null; recommendedOrderUnits: number
  weeklyPattern: boolean; unusualDays: number
}
export interface ForecastRun {
  run: ForecastRunSummary; firstForecastDay: string | null; historyFrom: string | null; historyTo: string | null; inputFingerprint: string | null
  modelVersion: string | null; serviceVersion: string | null; intervalLevel: number; backtestTestDays: number | null; backtestFolds: number | null
  backtestNote: string | null; elapsedMs: number | null; models: { key: string; label: string; note: string | null }[]
  skipped: { warehouseId: string; warehouseCode: string; productId: string; sku: string; days: number; reason: string }[]
  series: ForecastRow[]; method: string[]
}
export interface ForecastPoint { day: string; predicted: number; lower: number | null; upper: number | null; actual: number | null }
export interface ModelScore { model: string; label: string; mae: number; rmse: number; wape: number | null; mase: number | null; bias: number; points: number; folds: number; selected: boolean }
export interface Attribution { feature: string; description: string; meanAbsContribution: number; meanContribution: number; meanValue: number | null }
export interface SeriesDetail {
  row: ForecastRow; selectionReason: string; intervalNote: string | null; weeklyAcf: number | null; history: { day: string; units: number }[]
  forecast: ForecastPoint[]; backtest: ForecastPoint[]; scores: ModelScore[]; attributionMethod: string | null; attributionBase: number | null
  attributions: Attribution[]; unusualDays: { day: string; units: number; robustZ: number }[]; replenishmentBasis: string; leadTimeDays: number
}
export interface ModelComparison { model: string; label: string; positions: number; wape: number | null; mae: number; rmse: number; mase: number | null; bias: number; timesSelected: number }
export interface ForecastEvaluation { runId: string; number: string; comparedPositions: number; testDays: number | null; folds: number | null; note: string | null; models: ModelComparison[]; definitions: string[] }
export interface MlStatus {
  configured: boolean; reachable: boolean; serviceVersion: string | null; forecastModelVersion: string | null; solver: string | null; embeddingModel: string | null
  models: { key: string; label: string; minHistoryDays: number; attribution: boolean }[]; problem: string | null
}
export interface CreateForecast { horizonDays: number; warehouseId?: string | null; category?: string | null; productId?: string | null; intervalLevel?: number; model?: string | null }
export interface Paged<T> { items: T[]; page: number; pageSize: number; total: number }

const root = (w: string) => ['ws', w, 'intelligence'] as const
export const intelligenceKeys = {
  status: (w: string) => [...root(w), 'status'] as const,
  runs: (w: string) => [...root(w), 'forecasts'] as const,
  run: (w: string, id: string) => [...root(w), 'forecasts', id] as const,
  evaluation: (w: string, id: string) => [...root(w), 'forecasts', id, 'evaluation'] as const,
  series: (w: string, id: string, sid: string) => [...root(w), 'forecasts', id, 'series', sid] as const,
}

const busy = (s?: RunStatus) => s === 'Queued' || s === 'Running'

export const useMlStatus = (w: string) =>
  useQuery({ queryKey: intelligenceKeys.status(w), queryFn: () => api<MlStatus>(ws(w, '/intelligence/status')), staleTime: 60_000 })

export const useForecastRuns = (w: string) =>
  useQuery({
    queryKey: intelligenceKeys.runs(w), queryFn: () => api<Paged<ForecastRunSummary>>(ws(w, '/intelligence/forecasts?pageSize=30')),
    refetchInterval: q => (q.state.data?.items.some(r => busy(r.status)) ? 2000 : false),
  })

export const useForecastRun = (w: string, id: string | null) =>
  useQuery({
    queryKey: intelligenceKeys.run(w, id ?? ''), queryFn: () => api<ForecastRun>(ws(w, `/intelligence/forecasts/${id}`)), enabled: !!id,
    refetchInterval: q => (busy(q.state.data?.run.status) ? 1500 : false),
  })

export const useForecastEvaluation = (w: string, id: string | null, enabled: boolean) =>
  useQuery({ queryKey: intelligenceKeys.evaluation(w, id ?? ''), queryFn: () => api<ForecastEvaluation>(ws(w, `/intelligence/forecasts/${id}/evaluation`)), enabled: !!id && enabled })

export const useSeriesDetail = (w: string, id: string | null, sid: string | null) =>
  useQuery({ queryKey: intelligenceKeys.series(w, id ?? '', sid ?? ''), queryFn: () => api<SeriesDetail>(ws(w, `/intelligence/forecasts/${id}/series/${sid}`)), enabled: !!id && !!sid })

export function useCreateForecast(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (req: CreateForecast) => api<ForecastRun>(ws(w, '/intelligence/forecasts'), { method: 'POST', json: req }),
    onSuccess: run => { qc.setQueryData(intelligenceKeys.run(w, run.run.id), run); qc.invalidateQueries({ queryKey: intelligenceKeys.runs(w) }) },
  })
}

// ── Optimisation (mirror Metaspatial.Contracts.Intelligence) ─────────────────────────────────────────────

export type OptimizationKind = 'Transfers' | 'Procurement' | 'Logistics'
export interface OptimizationRunSummary {
  id: string; number: string; kind: OptimizationKind; status: RunStatus; solverStatus: string | null; provenOptimal: boolean; gap: number | null
  totalCost: number | null; baselineCost: number | null; expectedSavings: number | null; forecastRunId: string | null; forecastRunNumber: string | null
  requestedBy: string; createdAt: string; completedAt: string | null
}
export interface OptimizationRun {
  run: OptimizationRunSummary; horizonDays: number; requireFullCoverage: boolean; budget: number | null; timeLimitSeconds: number
  inputFingerprint: string | null; inputSummary: string | null; objectiveDescription: string | null; scope: string | null
  constraints: { name: string; detail: string; count: number | null }[]; assumptions: string[]; binding: string[]; infeasibility: string[]
  explanation: string | null; objective: number | null; bestBound: number | null; solverSeconds: number | null; serviceVersion: string | null; error: string | null
  plans: PlanOption[]; alternatives: { key: string; title: string; status: string; totalCost: number | null; detail: string; infeasibility: string[]; hasPlan: boolean }[]
  shortages: { warehouseId: string; warehouseCode: string; productId: string; sku: string; units: number; lostMargin: number }[]
  trips: { vehicle: string; fromCode: string; toCode: string; shipments: string[]; volumeM3: number; utilisation: number | null; departureHours: number; arrivalHours: number; cost: number }[]
  unassigned: { shipment: string; reasons: string[] }[]
  proposals: ProposalSummary[]; proposable: boolean; proposableNote: string | null
}
export interface SupplierTerms { supplierId: string; minOrderUnits: number; capacityUnits: number | null; orderCost: number }
export interface CreateOptimization {
  kind: 'transfers' | 'procurement' | 'logistics'; forecastRunId?: string | null; requireFullCoverage?: boolean; budget?: number | null
  timeLimitSeconds?: number; supplierTerms?: SupplierTerms[]
}

export const optimizationKeys = {
  runs: (w: string) => [...root(w), 'optimizations'] as const,
  run: (w: string, id: string) => [...root(w), 'optimizations', id] as const,
}

export const useOptimizationRuns = (w: string) =>
  useQuery({ queryKey: optimizationKeys.runs(w), queryFn: () => api<Paged<OptimizationRunSummary>>(ws(w, '/intelligence/optimizations?pageSize=30')) })

export const useOptimizationRun = (w: string, id: string | null) =>
  useQuery({ queryKey: optimizationKeys.run(w, id ?? ''), queryFn: () => api<OptimizationRun>(ws(w, `/intelligence/optimizations/${id}`)), enabled: !!id })

export function useCreateOptimization(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (req: CreateOptimization) => api<OptimizationRun>(ws(w, '/intelligence/optimizations'), { method: 'POST', json: req }),
    onSuccess: run => { qc.setQueryData(optimizationKeys.run(w, run.run.id), run); qc.invalidateQueries({ queryKey: optimizationKeys.runs(w) }) },
    onSettled: () => qc.invalidateQueries({ queryKey: optimizationKeys.runs(w) }),
  })
}

export function useProposeOptimization(w: string, runId: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (req: { optionKey: string; note: string | null }) =>
      api<ProposalDetail>(ws(w, `/intelligence/optimizations/${runId}/proposals`), { method: 'POST', json: req }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: optimizationKeys.run(w, runId) })
      qc.invalidateQueries({ queryKey: ['ws', w, 'proposals'] })
    },
  })
}

// ── Predictive twin (mirror Metaspatial.Contracts.Intelligence) ──────────────────────────────────────────

export interface RiskOutcome {
  stockoutProbability: number; probabilityMargin: number; expectedLostUnits: number; lostUnitsP90: number; expectedLostMargin: number
  medianStockoutDay: number | null; endStockP10: number; endStockP50: number; endStockP90: number
}
export interface RiskSimulationSummary {
  id: string; number: string; horizonDays: number; trials: number; planLabel: string | null; positions: number; atRisk: number; atRiskWithPlan: number | null
  expectedLostUnits: number; expectedLostUnitsWithPlan: number | null; expectedLostMargin: number; expectedLostMarginWithPlan: number | null
  requestedBy: string; createdAt: string
}
export interface RiskSite {
  warehouseId: string; warehouseCode: string; positions: number; maxStockoutProbability: number; maxStockoutProbabilityWithPlan: number | null
  atRisk: number; atRiskWithPlan: number | null; expectedLostUnits: number; expectedLostUnitsWithPlan: number | null; expectedLostMargin: number
  expectedLostMarginWithPlan: number | null
}
export interface RiskPosition {
  warehouseId: string; warehouseCode: string; productId: string; sku: string; available: number; inbound: number; forecastUnits: number
  demandSource: string; asIs: RiskOutcome; withPlan: RiskOutcome | null
}
export interface RiskSimulation {
  simulation: RiskSimulationSummary; forecastRunId: string | null; forecastRunNumber: string | null; warehouseId: string | null; seed: number
  demandShockPercent: number; supplierDelayDays: number; proposalId: string | null; optimizationRunId: string | null; optionKey: string | null
  inputFingerprint: string | null; elapsedMs: number; method: string[]; sites: RiskSite[]; positions: RiskPosition[]
  curve: { day: number; stockoutProbability: number; stockoutProbabilityWithPlan: number | null }[]
  planMoves: { fromWarehouseId: string; toWarehouseId: string; trucks: number; units: number }[]
}
export interface CreateRiskSimulation {
  forecastRunId?: string | null; warehouseId?: string | null; trials?: number; horizonDays?: number | null; demandShockPercent?: number
  supplierDelayDays?: number; proposalId?: string | null; optimizationRunId?: string | null; optionKey?: string | null; seed?: number | null
}

export const simulationKeys = {
  list: (w: string) => [...root(w), 'simulations'] as const,
  one: (w: string, id: string) => [...root(w), 'simulations', id] as const,
}
export const useRiskSimulations = (w: string) =>
  useQuery({ queryKey: simulationKeys.list(w), queryFn: () => api<Paged<RiskSimulationSummary>>(ws(w, '/intelligence/simulations?pageSize=30')) })
export const useRiskSimulation = (w: string, id: string | null) =>
  useQuery({ queryKey: simulationKeys.one(w, id ?? ''), queryFn: () => api<RiskSimulation>(ws(w, `/intelligence/simulations/${id}`)), enabled: !!id })
export function useCreateRiskSimulation(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (req: CreateRiskSimulation) => api<RiskSimulation>(ws(w, '/intelligence/simulations'), { method: 'POST', json: req }),
    onSuccess: s => { qc.setQueryData(simulationKeys.one(w, s.simulation.id), s); qc.invalidateQueries({ queryKey: simulationKeys.list(w) }) },
  })
}
