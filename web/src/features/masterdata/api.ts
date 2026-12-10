import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { CategoryRecord, ImportKind, ImportResult, LaneRecord, MasterDataSummary, ProductRecord, SiteRecord, StockPolicyRecord, SupplierRecord, VehicleRecord } from '@/lib/types'

export type MasterKind = 'categories' | 'sites' | 'lanes' | 'vehicles' | 'products' | 'suppliers'
export interface MasterRecordMap {
  categories: CategoryRecord; sites: SiteRecord; lanes: LaneRecord; vehicles: VehicleRecord; products: ProductRecord; suppliers: SupplierRecord
}

const root = (w: string) => ['ws', w, 'master'] as const
export const masterKeys = {
  summary: (w: string) => [...root(w), 'summary'] as const,
  list: (w: string, kind: string) => [...root(w), kind] as const,
  policies: (w: string) => [...root(w), 'stock-policies'] as const,
  imports: (w: string) => [...root(w), 'imports'] as const,
}

export const useMasterSummary = (w: string) =>
  useQuery({ queryKey: masterKeys.summary(w), queryFn: () => api<MasterDataSummary>(ws(w, '/master/summary')) })

export function useMasterList<K extends MasterKind>(w: string, kind: K, enabled = true) {
  return useQuery({ queryKey: masterKeys.list(w, kind), queryFn: () => api<MasterRecordMap[K][]>(ws(w, `/master/${kind}`)), enabled })
}

export const useStockPolicies = (w: string, enabled = true) =>
  useQuery({ queryKey: masterKeys.policies(w), queryFn: () => api<StockPolicyRecord[]>(ws(w, '/master/stock-policies')), enabled })

/** Master data feeds most other views (twin, inventory, logistics), so a change refreshes the whole workspace. */
function useRefresh(w: string) {
  const qc = useQueryClient()
  return async () => {
    await qc.cancelQueries({ queryKey: ['ws', w] })
    qc.invalidateQueries({ queryKey: ['ws', w] })
  }
}

export function useSaveRecord(w: string, kind: MasterKind | 'zones') {
  const refresh = useRefresh(w)
  return useMutation({
    mutationFn: ({ id, parentId, body }: { id?: string; parentId?: string; body: unknown }) => {
      const path = kind === 'zones' ? `/master/sites/${parentId}/zones${id ? `/${id}` : ''}` : `/master/${kind}${id ? `/${id}` : ''}`
      return api<unknown>(ws(w, path), { method: id ? 'PUT' : 'POST', json: body })
    },
    onSuccess: refresh,
    meta: { silent: true },
  })
}

export function useDeleteRecord(w: string, kind: MasterKind | 'zones') {
  const refresh = useRefresh(w)
  return useMutation({
    mutationFn: ({ id, parentId }: { id: string; parentId?: string }) =>
      api<unknown>(ws(w, kind === 'zones' ? `/master/sites/${parentId}/zones/${id}` : `/master/${kind}/${id}`), { method: 'DELETE' }),
    onSuccess: refresh,
    meta: { silent: true },
  })
}

export function useSetPolicy(w: string) {
  const refresh = useRefresh(w)
  return useMutation({
    mutationFn: (body: { warehouseId: string; productId: string; safetyStock: number; reorderPoint: number }) =>
      api<StockPolicyRecord>(ws(w, '/master/stock-policies'), { method: 'PUT', json: body }),
    onSuccess: refresh,
    meta: { silent: true },
  })
}

export const useImportKinds = (w: string, base: 'master' | 'inventory' = 'master') =>
  useQuery({ queryKey: [...masterKeys.imports(w), base], queryFn: () => api<ImportKind[]>(ws(w, `/${base}/imports`)), staleTime: Infinity })

/** Uploads a CSV file; with dryRun the server only checks it. */
export function useImportCsv(w: string, base: 'master' | 'inventory' = 'master') {
  const refresh = useRefresh(w)
  return useMutation({
    mutationFn: ({ kind, csv, dryRun }: { kind: string; csv: string; dryRun: boolean }) =>
      api<ImportResult>(ws(w, `/${base}/imports/${kind}?dryRun=${dryRun}`), { method: 'POST', body: csv, headers: { 'Content-Type': 'text/csv' } }),
    onSuccess: r => { if (r.applied) void refresh() },
    meta: { silent: true },
  })
}

export const templateUrl = (w: string, kind: string, base: 'master' | 'inventory' = 'master') => `/api/v1${ws(w, `/${base}/imports/${kind}/template.csv`)}`
