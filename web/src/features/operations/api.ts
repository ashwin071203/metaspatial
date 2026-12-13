import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { TrackingStatus } from '@/lib/types'
import { invalidateLiveData, simKeys } from '@/features/simulation/useSimulationLink'

// ── Types (mirror Metaspatial.Contracts.Operations) ─────────────────────────────────────────────────────

export interface SupplierScorecard {
  id: string; code: string; name: string; city: string; categories: string[]; leadTimeDays: number; priceIndex: number; distanceToHubKm: number
  orders: number; delivered: number; onTime: number; onTimeRate: number; averageDelayHours: number | null; openOrders: number; spend: number
  lastDelivery: string | null
}
export type RfqStatus = 'Open' | 'Awarded' | 'Cancelled'
export interface RfqSummary {
  id: string; number: string; status: RfqStatus; productId: string; sku: string; productName: string; category: string; warehouseId: string
  warehouseCode: string; units: number; issuedAt: string; neededBy: string; quoteCount: number; bestLandedTotal: number | null
  awardedSupplier: string | null; purchaseOrderNumber: string | null; createdBy: string; createdAt: string
}
export interface Quote {
  id: string; supplierId: string; supplierCode: string; supplierName: string; city: string; unitPrice: number; goodsTotal: number; freight: number
  landedTotal: number; landedUnitCost: number; leadTimeHours: number; promisedBy: string; meetsNeedBy: boolean; onTimeRate: number
  riskAdjustedCost: number; recommended: boolean; awarded: boolean
}
export interface RfqDetail {
  rfq: RfqSummary; note: string | null; standardUnitCost: number; simulationTime: string; quotes: Quote[]; recommendation: string
  awardedBy: string | null; awardedAt: string | null
  permissions: { canAward: boolean; awardBlockedReason: string | null; canCancel: boolean; approvalLimit: number }
}
export type PoStatus = 'Open' | 'Overdue' | 'Received' | 'ReceivedLate' | 'Cancelled'
export interface PurchaseOrder {
  id: string; number: string; source: 'RFQ' | 'Proposal' | 'History' | 'Manual'; supplierCode: string | null; supplierName: string | null; productId: string
  sku: string; productName: string; warehouseCode: string; units: number; unitPrice: number | null; goodsCost: number; freightCost: number
  totalCost: number; landedUnitCost: number; standardUnitCost: number; variancePct: number; orderedAt: string; promisedArrival: string
  status: PoStatus; receivedAt: string | null; delayHours: number | null; rfqNumber: string | null
  cancelledAt: string | null; canReceive: boolean; canCancel: boolean
}

export interface FleetVehicle {
  id: string; registration: string; type: string; capacityM3: number; costPerKm: number; status: string; locationCode: string | null
  homeCode: string; returnsAt: string | null; assignment: string | null; free: boolean
}
export interface LogisticsShipment {
  id: string; number: string; originCode: string; destinationCode: string; laneId: string; vehicleRegistration: string; status: string
  plannedDeparture: string; departedAt: string | null; eta: string; deliveredAt: string | null; units: number; value: number; loadM3: number
  loadShare: number; tripCost: number; canCancel: boolean; canDepart: boolean; canDeliver: boolean
  canTrack: boolean; tracking: TrackingStatus | null
}
export interface LaneSummary {
  id: string; originWarehouseId: string; originCode: string; destinationWarehouseId: string; destinationCode: string; corridor: string
  distanceKm: number; transitHours: number; toll: number; closed: boolean; activeShipments: number; tripCostLargestTruck: number
}
export interface LogisticsOverview {
  simulationTime: string; vehicles: FleetVehicle[]; lanes: LaneSummary[]; openShipments: LogisticsShipment[]; recentShipments: LogisticsShipment[]
  canDispatch: boolean; isLive: boolean
}
export interface DispatchableStock {
  productId: string; sku: string; productName: string; category: string; available: number; queued: number; dispatchable: number
  unitVolumeM3: number; daysOfCover: number
}
export interface DispatchOptions { warehouseId: string; code: string; freeVehicles: FleetVehicle[]; stock: DispatchableStock[]; lanes: LaneSummary[] }
export interface DispatchRequest {
  originWarehouseId: string; destinationWarehouseId: string; vehicleId: string; departInHours: number
  lines: { productId: string; units: number }[]; note: string | null
}

export interface SpendLine { key: string; label: string; amount: number; count: number }
export interface FinanceSummary {
  periodStart: string; periodEnd: string
  kpis: { procurementSpend: number; inboundFreight: number; landedCostVariance: number; transportCost: number; lostMargin: number
    inventoryValue: number; inventoryInTransit: number; carryingCostPerDay: number }
  spendBySupplier: SpendLine[]; spendByCategory: SpendLine[]; transportByLane: SpendLine[]
  sites: { code: string; name: string; value: number; carryingCostPerDay: number; lostMargin: number }[]
  landedCosts: PurchaseOrder[]; assumptions: string[]
}

// ── Queries ─────────────────────────────────────────────────────────────────────────────────────────────

export const opsKeys = {
  suppliers: (w: string) => ['ws', w, 'procurement', 'suppliers'] as const,
  rfqs: (w: string) => ['ws', w, 'procurement', 'rfqs'] as const,
  rfq: (w: string, id: string) => ['ws', w, 'procurement', 'rfqs', id] as const,
  pos: (w: string, status: string) => ['ws', w, 'procurement', 'pos', status] as const,
  logistics: (w: string) => ['ws', w, 'logistics'] as const,
  options: (w: string, site: string) => ['ws', w, 'logistics', 'options', site] as const,
  finance: (w: string) => ['ws', w, 'finance'] as const,
}

export const useSuppliers = (w: string) =>
  useQuery({ queryKey: opsKeys.suppliers(w), queryFn: () => api<SupplierScorecard[]>(ws(w, '/procurement/suppliers')), staleTime: 30_000 })
export const useRfqs = (w: string) =>
  useQuery({ queryKey: opsKeys.rfqs(w), queryFn: () => api<RfqSummary[]>(ws(w, '/procurement/rfqs')), staleTime: 15_000 })
export const useRfq = (w: string, id: string | null) =>
  useQuery({ queryKey: opsKeys.rfq(w, id ?? ''), queryFn: () => api<RfqDetail>(ws(w, `/procurement/rfqs/${id}`)), enabled: !!id, staleTime: 15_000 })
export const usePurchaseOrders = (w: string, status: string) =>
  useQuery({ queryKey: opsKeys.pos(w, status), queryFn: () => api<PurchaseOrder[]>(ws(w, `/procurement/purchase-orders?status=${status}`)), staleTime: 15_000 })
export const useLogistics = (w: string) =>
  useQuery({ queryKey: opsKeys.logistics(w), queryFn: () => api<LogisticsOverview>(ws(w, '/logistics')), staleTime: 10_000 })
export const useDispatchOptions = (w: string, site: string | null) =>
  useQuery({ queryKey: opsKeys.options(w, site ?? ''), queryFn: () => api<DispatchOptions>(ws(w, `/logistics/dispatch-options/${site}`)), enabled: !!site })
export const useFinance = (w: string) =>
  useQuery({ queryKey: opsKeys.finance(w), queryFn: () => api<FinanceSummary>(ws(w, '/finance/summary')), staleTime: 15_000 })

// ── Mutations ───────────────────────────────────────────────────────────────────────────────────────────

function useSettle(w: string) {
  const qc = useQueryClient()
  return () => {
    void invalidateLiveData(qc, w)
    void qc.invalidateQueries({ queryKey: simKeys.events(w) })
    void qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] })
  }
}

export function useCreateRfq(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (body: { productId: string; warehouseId: string; units: number; neededInDays: number; note: string | null }) =>
      api<RfqDetail>(ws(w, '/procurement/rfqs'), { method: 'POST', json: body }),
    onSuccess: d => {
      qc.setQueryData(opsKeys.rfq(w, d.rfq.id), d)
      void qc.invalidateQueries({ queryKey: opsKeys.rfqs(w), exact: true })
    },
  })
}

export function useAwardRfq(w: string) {
  const qc = useQueryClient()
  const settle = useSettle(w)
  return useMutation({
    mutationFn: ({ id, quoteId }: { id: string; quoteId: string }) => api<RfqDetail>(ws(w, `/procurement/rfqs/${id}/award`), { method: 'POST', json: { quoteId } }),
    onSuccess: d => { qc.setQueryData(opsKeys.rfq(w, d.rfq.id), d); settle() },
    onError: () => void qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] }),
  })
}

export function useCancelRfq(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api<RfqDetail>(ws(w, `/procurement/rfqs/${id}/cancel`), { method: 'POST' }),
    onSuccess: d => { qc.setQueryData(opsKeys.rfq(w, d.rfq.id), d); void qc.invalidateQueries({ queryKey: opsKeys.rfqs(w), exact: true }) },
  })
}

export function useDispatch(w: string) {
  const settle = useSettle(w)
  return useMutation({
    mutationFn: (body: DispatchRequest) => api<LogisticsShipment>(ws(w, '/logistics/dispatches'), { method: 'POST', json: body }),
    onSuccess: settle,
  })
}

export function useCancelShipment(w: string) {
  const settle = useSettle(w)
  return useMutation({
    mutationFn: (id: string) => api<LogisticsShipment>(ws(w, `/logistics/shipments/${id}/cancel`), { method: 'POST' }),
    onSuccess: settle,
  })
}

// ── Live workspaces: purchase orders and shipments recorded by people ───────────────────────────────────

export interface PlaceOrderRequest {
  warehouseId: string; productId: string; supplierId: string | null; units: number; unitPrice: number; freight: number; promisedArrival: string
}

export function usePlaceOrder(w: string) {
  const settle = useSettle(w)
  return useMutation({
    mutationFn: (body: PlaceOrderRequest) => api<PurchaseOrder>(ws(w, '/procurement/purchase-orders'), { method: 'POST', json: body }),
    meta: { silent: true },
    onSuccess: settle,
  })
}

export function useReceiveOrder(w: string) {
  const settle = useSettle(w)
  return useMutation({
    mutationFn: ({ id, receivedAt, note }: { id: string; receivedAt?: string | null; note?: string | null }) =>
      api<PurchaseOrder>(ws(w, `/procurement/purchase-orders/${id}/receive`), { method: 'POST', json: { receivedAt: receivedAt ?? null, note: note ?? null } }),
    onSuccess: settle,
  })
}

export function useCancelOrder(w: string) {
  const settle = useSettle(w)
  return useMutation({
    mutationFn: (id: string) => api<PurchaseOrder>(ws(w, `/procurement/purchase-orders/${id}/cancel`), { method: 'POST' }),
    onSuccess: settle,
  })
}

export function useShipmentStep(w: string, step: 'depart' | 'deliver') {
  const settle = useSettle(w)
  return useMutation({
    mutationFn: (id: string) => api<LogisticsShipment>(ws(w, `/logistics/shipments/${id}/${step}`), { method: 'POST' }),
    onSuccess: settle,
  })
}

/** Makes the private link the driver opens to share GPS for this trip; any earlier link stops working. */
export function useTrackingLink(w: string) {
  const settle = useSettle(w)
  return useMutation({
    mutationFn: (id: string) => api<{ linkPath: string; expiresAt: string }>(ws(w, `/logistics/shipments/${id}/tracking-link`), { method: 'POST' }),
    onSuccess: settle,
  })
}
