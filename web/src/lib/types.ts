// Mirrors Metaspatial.Contracts — the API's public shape (never database entities).
export interface Membership { workspaceId: string; workspaceName: string; organizationId: string; organizationName: string; roleKey: string; roleName: string }
export interface Me { userId: string; email: string; displayName: string; memberships: Membership[] }
export interface WorkspaceContext {
  workspaceId: string; workspaceName: string; organizationId: string; organizationName: string; currency: string
  simulationTime: string; isSimulated: boolean; roleKey: string; roleName: string; approvalLimit: number; permissions: string[]
  /** Set for 24 h after an administrator-issued password reset: approval authority is withheld until then. */
  approvalsPausedUntil?: string | null
  /** The public demo company, shared by every visitor: people, roles and master data are read-only. */
  sharedDemo?: boolean
}
export interface Paged<T> { items: T[]; page: number; pageSize: number; total: number }

export type Health = 'healthy' | 'warning' | 'critical'
export interface WarehouseSummary {
  id: string; code: string; name: string; city: string; kind: 'Hub' | 'Regional'; latitude: number; longitude: number
  capacityM3: number; usedM3: number; utilization: number; inventoryValue: number; skuCount: number; lowCount: number
  criticalCount: number; stockoutCount: number; dockCount: number; health: Health
}
export interface Lane { id: string; originWarehouseId: string; destinationWarehouseId: string; corridor: string; distanceKm: number; transitHours: number; isDisrupted: boolean; activeShipments: number }
export interface Vehicle { id: string; registration: string; type: string; capacityM3: number; costPerKm: number; status: string; currentWarehouseId: string | null; homeWarehouseId: string }
/** A truck's latest GPS position, from the driver's phone. */
export interface GpsFix { latitude: number; longitude: number; accuracyM: number; speedKmh: number | null; heading: number | null; recordedAt: string; sharing: boolean }
export interface TrackingStatus { state: 'Waiting' | 'Sharing' | 'Stopped'; lastSeenAt: string | null }
export interface PositionUpdate { shipmentId: string; gps: GpsFix | null; tracking: TrackingStatus }
export interface Shipment {
  id: string; number: string; originWarehouseId: string; destinationWarehouseId: string; laneId: string; vehicleId: string
  vehicleRegistration: string; status: 'Planned' | 'Loading' | 'InTransit' | 'Delayed' | 'Delivered' | 'Cancelled'
  departedAt: string | null; eta: string; progress: number; units: number; value: number; loadM3: number
  gps?: GpsFix | null
}
export interface NetworkSnapshot { simulationTime: string; warehouses: WarehouseSummary[]; lanes: Lane[]; vehicles: Vehicle[]; shipments: Shipment[] }
export interface Zone { id: string; code: string; name: string; kind: 'Storage' | 'Inbound' | 'Outbound' | 'Staging'; category: string | null; capacityM3: number; usedM3: number; utilization: number; skuCount: number; atRiskCount: number }
export interface WarehouseDetail { summary: WarehouseSummary; zones: Zone[]; atRisk: InventoryRow[]; inbound: Shipment[]; outbound: Shipment[]; vehiclesOnSite: Vehicle[] }

export type StockStatus = 'Healthy' | 'Low' | 'Critical' | 'Stockout'
export interface InventoryRow {
  balanceId: string; warehouseId: string; warehouseCode: string; city: string; productId: string; sku: string; productName: string; category: string
  onHand: number; reserved: number; available: number; safetyStock: number; reorderPoint: number; averageDailyDemand: number
  daysOfCover: number | null; status: StockStatus; unitCost: number; value: number
}

export interface Kpi { key: string; label: string; value: number; format: 'currency' | 'percent' | 'number' | 'days'; tone: 'positive' | 'warning' | 'critical' | 'neutral'; formula: string; explanation: string; link: string | null }
export interface Overview { simulationTime: string; kpis: Kpi[] }

export interface Member { memberId: string; userId: string; displayName: string; email: string; roleId: string; roleKey: string; roleName: string; joinedAt: string }
export interface Role { id: string; key: string; name: string; description: string; isSystem: boolean; approvalLimit: number; permissions: string[]; memberCount: number }
export interface Permission { key: string; module: string; description: string }
export interface AuditEvent { id: string; occurredAt: string; actorName: string; actorUserId: string | null; action: string; resourceType: string; resourceId: string | null; outcome: 'Success' | 'Denied' | 'Failed'; before: string | null; after: string | null; detail: string | null }

export interface SimulationState { simulationTime: string; running: boolean; speed: number; allowedSpeeds: number[]; baselineTime: string | null
  /** A live workspace follows real time and has no clock to run. */
  isLive?: boolean
}
export type SimulationEventKind = 'ShipmentDeparted' | 'ShipmentShortShipped' | 'ShipmentCancelled' | 'ShipmentDelivered' | 'SupplierReceipt' | 'StockLow' | 'StockCritical' | 'Stockout' | 'ClockReset' | 'NoVehicleAvailable' | 'AutoPaused' | 'ProposalExecuted'
  | 'DisruptionStarted' | 'DisruptionEnded' | 'ShipmentDelayed' | 'ShipmentHeld' | 'SupplierReceiptMissed' | 'LinehaulHeld' | 'CheckpointRestored' | 'ShipmentPlanned'
export interface SimulationEvent {
  id: string; occurredAt: string; kind: SimulationEventKind; severity: 'Info' | 'Warning' | 'Critical'; title: string; detail: string | null
  warehouseId: string | null; shipmentId: string | null; productId: string | null
}

// ── Directives & AI workforce ──────────────────────────────────────────────────────────────────────────
export type DirectiveIntent = 'replenish' | 'surge' | 'rebalance' | 'assess'
export type DirectiveStatus = 'Queued' | 'Running' | 'Completed' | 'Failed'
export type AgentTaskStatus = 'Pending' | 'Running' | 'Succeeded' | 'Failed' | 'Skipped'
export type AgentKind = 'Supervisor' | 'Demand' | 'Inventory' | 'Logistics' | 'Procurement' | 'Finance'

export interface DirectiveRequirements {
  intent: DirectiveIntent; warehouseCodes: string[]; categories: string[]; skus: string[]; horizonDays: number
  budgetInr: number | null; demandSurgePercent: number | null; urgent: boolean
}
export interface InterpretedToken { kind: 'intent' | 'site' | 'category' | 'sku' | 'horizon' | 'budget' | 'surge' | 'urgency'; text: string; label: string }
export interface DirectiveInterpretation {
  requirements: DirectiveRequirements; intentLabel: string; restatement: string; tokens: InterpretedToken[]; notes: string[]
  isActionable: boolean; problem: string | null
  /** "ai" when Claude read the text (validated server-side), "rules" for the built-in parser. */
  source: 'ai' | 'rules'; model: string | null
}
export interface AssistantStatus { enabled: boolean; model: string | null }
export interface DirectiveSummary {
  id: string; number: string; text: string; intent: DirectiveIntent; status: DirectiveStatus; submittedBy: string; submittedAt: string
  simulationTime: string; completedAt: string | null; summary: string | null; error: string | null; tasksDone: number; tasksTotal: number
}
export interface AgentTask {
  id: string; sequence: number; key: string; agent: AgentKind; title: string; dependsOn: string[]; status: AgentTaskStatus
  attempts: number; maxAttempts: number; budgetMs: number; startedAt: string | null; finishedAt: string | null; durationMs: number | null
  summary: string | null; error: string | null; output: unknown
}
export interface PositionRisk {
  warehouseId: string; warehouseCode: string; productId: string; sku: string; productName: string; available: number; inbound: number
  forecastUnits: number; safetyStock: number; safetyBreachDay: number | null; stockoutDay: number | null; shortfall: number; projectedLostUnits: number
}
export interface MoveLine { productId: string; sku: string; units: number }
export interface PlannedMove {
  fromWarehouseId: string; fromCode: string; toWarehouseId: string; toCode: string; laneId: string; trucks: number; units: number
  value: number; volumeM3: number; departure: string; eta: string; cost: number; lines: MoveLine[]
}
export interface PlannedPurchase {
  warehouseId: string; warehouseCode: string; productId: string; sku: string; units: number; cost: number; expectedArrival: string
  supplierId?: string | null; supplierCode?: string | null
}
export interface PlanOption {
  key: string; title: string; description: string; moves: PlannedMove[]; purchases: PlannedPurchase[]; transportCost: number; purchaseCost: number
  totalCost: number; unitsMoved: number; lostUnits: number; lostMargin: number; marginProtected: number; netBenefit: number
  withinBudget: boolean; recommended: boolean; caveats: string[]
}
export interface Plan {
  headline: string; rationale: string; recommendedOptionKey: string | null; options: PlanOption[]; affectedWarehouseIds: string[]
  risks: PositionRisk[]; assumptions: string[]
}
export interface DirectiveDetail { directive: DirectiveSummary; interpretation: DirectiveInterpretation; tasks: AgentTask[]; plan: Plan | null }

// ── Proposals & approvals ──────────────────────────────────────────────────────────────────────────────
export type ProposalStatus = 'Pending' | 'Executed' | 'Failed' | 'Rejected' | 'Withdrawn' | 'Superseded'
export interface ProposalSummary {
  /** directiveNumber holds the source's number (DIR-… or OPT-…); directiveId is null for optimisation proposals. */
  id: string; number: string; directiveId: string | null; directiveNumber: string; optionKey: string; title: string; status: ProposalStatus
  totalCost: number; netBenefit: number; proposedByUserId: string; proposedBy: string; proposedAt: string; decidedBy: string | null
  closedAt: string | null; outcome: string | null; source?: 'Directive' | 'Optimization'; optimizationRunId?: string | null
}
export interface ProposalDecision { name: string; roleName: string; approvalLimit: number; decision: 'Approved' | 'Rejected'; comment: string | null; decidedAt: string }
export interface ApprovalRoute { roleName: string; approvalLimit: number; members: number }
export interface ExecutedShipment { id: string; number: string; fromCode: string; toCode: string; vehicle: string; units: number; plannedDeparture: string; eta: string }
export interface ExecutedOrder { id: string; number: string; warehouseCode: string; sku: string; units: number; cost: number; expectedArrival: string }
export interface ProposalDetail {
  proposal: ProposalSummary; description: string; planHeadline: string; note: string | null; plannedAt: string
  option: PlanOption; alternatives: PlanOption[]; decisions: ProposalDecision[]; routing: ApprovalRoute[]
  execution: { shipments: ExecutedShipment[]; orders: ExecutedOrder[] } | null; executedAtSimulationTime: string | null
  viewer: { canDecide: boolean; cannotDecideReason: string | null; canWithdraw: boolean }
}
export interface ProposalPreview {
  id: string; number: string; title: string; totalCost: number
  moves: { fromWarehouseId: string; toWarehouseId: string; trucks: number; units: number }[]; purchaseWarehouseIds: string[]
}

// ── Scenario Studio ────────────────────────────────────────────────────────────────────────────────────
export type DisruptionKind = 'LaneClosure' | 'SupplierDelay' | 'DemandSpike'
export interface DisruptionSpec {
  kind: DisruptionKind; laneId: string | null; warehouseId: string | null; category: string | null; percent: number | null
  startHours: number; durationHours: number; label?: string | null
}
export interface Disruption {
  id: string; kind: DisruptionKind; label: string; laneId: string | null; warehouseId: string | null; category: string | null; percent: number
  startsAt: string; endsAt: string
}
export interface LiveDisruption extends Disruption {
  status: 'Scheduled' | 'Active' | 'Ended' | 'Cancelled'; note: string | null; createdBy: string; createdAt: string; scenarioId: string | null; canCancel: boolean
}
export interface Checkpoint {
  id: string; name: string; note: string | null; simulationTime: string; positions: number; openShipments: number; disruptions: number
  createdBy: string; createdAt: string
}
export interface ScenarioSummary {
  id: string; number: string; name: string; description: string | null; status: 'Completed' | 'Failed'; startLabel: string; startTime: string
  horizonDays: number; disruptionCount: number; lostUnitsControl: number; lostUnitsVariant: number; lostMarginDelta: number
  createdBy: string; createdAt: string; runMs: number
}
export interface WorldKpis {
  demandUnits: number; servedUnits: number; lostUnits: number; fillRate: number; lostRevenue: number; lostMargin: number; stockoutEvents: number
  shipmentsDelivered: number; shipmentsDelayed: number; linehaulsHeld: number; receiptsMissed: number; endInventoryValue: number
}
export interface SiteDay { warehouseId: string; utilization: number; available: number; critical: number; stockouts: number; health: 'healthy' | 'warning' | 'critical'; lostUnits: number }
export interface LaneDay { laneId: string; inTransit: number; closed: boolean }
export interface DaySnapshot { day: number; at: string; demand: number; served: number; lost: number; sites: SiteDay[]; lanes: LaneDay[] }
export interface WorldEvent { at: string; kind: SimulationEventKind; severity: 'Info' | 'Warning' | 'Critical'; title: string; detail: string | null; warehouseId: string | null }
export interface WorldResult { kpis: WorldKpis; days: DaySnapshot[]; events: WorldEvent[] }
export interface ScenarioResult {
  start: string; end: string; sites: { id: string; code: string; name: string; kind: string }[]; control: WorldResult; variant: WorldResult
}
export interface ScenarioDetail { scenario: ScenarioSummary; disruptions: Disruption[]; result: ScenarioResult | null; error: string | null; canInject: boolean }

// ── Installation, invitations and passwords ────────────────────────────────────────────────────────────
export interface SystemStatus {
  setupRequired: boolean; demoEnabled: boolean; setupCodeRequired: boolean
  /** Showcase mode: demo roles sign in with one click, no password. */
  demoOneClick?: boolean
  demoAccounts: { roleName: string; email: string; roleKey?: string; displayName?: string }[]
}
export interface InvitationPreview {
  email: string; displayName: string; workspaceName: string; organizationName: string; roleName: string; accountExists: boolean; expiresAt: string
}
export type InvitationStatus = 'Pending' | 'Expired' | 'Revoked' | 'Accepted'
export interface Invitation {
  id: string; email: string; displayName: string; roleId: string; roleName: string; status: InvitationStatus; createdAt: string; expiresAt: string
  invitedBy: string
}
export interface InvitationLink { invitation: Invitation; linkPath: string }
export interface PasswordResetLink { linkPath: string; expiresAt: string }

// ── Master data ─────────────────────────────────────────────────────────────────────────────────────────
export interface MasterDataSummary { categories: number; sites: number; zones: number; lanes: number; vehicles: number; products: number; suppliers: number; stockPolicies: number; canManage: boolean }
export interface CategoryRecord { id: string; name: string; description: string | null; products: number; suppliers: number }
export interface ZoneRecord { id: string; code: string; name: string; kind: string; capacityM3: number; category: string | null }
export interface SiteRecord { id: string; code: string; name: string; city: string; kind: string; latitude: number; longitude: number; capacityM3: number; dockCount: number; zones: ZoneRecord[]; positions: number; vehicles: number; lanes: number }
export interface LaneRecord { id: string; originWarehouseId: string; originCode: string; destinationWarehouseId: string; destinationCode: string; corridor: string; distanceKm: number; transitHours: number; tollPerTrip: number }
export interface VehicleRecord { id: string; registration: string; type: string; capacityM3: number; capacityKg: number; costPerKm: number; homeWarehouseId: string; homeCode: string; status: string }
export interface ProductRecord { id: string; sku: string; name: string; category: string; unitCost: number; unitPrice: number; unitVolumeM3: number; unitWeightKg: number }
export interface SupplierRecord { id: string; code: string; name: string; city: string; latitude: number | null; longitude: number | null; categories: string[]; leadTimeDays: number }
export interface StockPolicyRecord { id: string; warehouseId: string; warehouseCode: string; productId: string; sku: string; productName: string; onHand: number; safetyStock: number; reorderPoint: number; averageDailyDemand: number }
export interface ImportColumn { name: string; required: boolean; description: string; example: string }
export interface ImportKind { kind: string; label: string; description: string; matchedOn: string; columns: ImportColumn[] }
export interface ImportResult { kind: string; dryRun: boolean; applied: boolean; rows: number; created: number; updated: number; errors: { row: number; message: string }[] }
