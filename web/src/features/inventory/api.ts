import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { InventoryRow, Paged } from '@/lib/types'

/** Mirrors Metaspatial.Contracts.Inventory.StockMovementDto. */
export type MovementKind = 'Opening' | 'Receipt' | 'Sale' | 'TransferOut' | 'TransferIn' | 'Adjustment' | 'Count'
export interface StockMovement {
  id: string; warehouseId: string; warehouseCode: string; productId: string; sku: string; productName: string; kind: MovementKind
  quantity: number; delta: number; balanceAfter: number; occurredAt: string; recordedAt: string; reference: string | null; note: string | null
  recordedBy: string; sourceType: string | null; sourceId: string | null
}
export interface RecordMovementRequest {
  warehouseId: string; productId: string; kind: 'Receipt' | 'Sale' | 'Adjustment' | 'Count'; quantity: number
  occurredAt: string | null; reference: string | null; note: string | null
}
export interface RecordedMovement { movement: StockMovement; position: InventoryRow }

export const movementKeys = {
  list: (w: string, q: Record<string, string>) => ['ws', w, 'inventory', 'movements', q] as const,
}

export function useMovements(w: string, q: Record<string, string>) {
  const qs = new URLSearchParams(Object.entries(q).filter(([, v]) => v)).toString()
  return useQuery({
    queryKey: movementKeys.list(w, q),
    queryFn: () => api<Paged<StockMovement>>(ws(w, `/inventory/movements${qs ? `?${qs}` : ''}`)),
    placeholderData: keepPreviousData,
  })
}

export function useRecordMovement(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (body: RecordMovementRequest) => api<RecordedMovement>(ws(w, '/inventory/movements'), { method: 'POST', json: body }),
    meta: { silent: true },
    onSuccess: async () => {
      await qc.cancelQueries({ queryKey: ['ws', w] })
      void qc.invalidateQueries({ queryKey: ['ws', w] })
    },
  })
}

export const movementLabel: Record<MovementKind, string> = {
  Opening: 'Opening stock', Receipt: 'Receipt', Sale: 'Sale', TransferOut: 'Transfer out', TransferIn: 'Transfer in', Adjustment: 'Adjustment', Count: 'Count',
}
