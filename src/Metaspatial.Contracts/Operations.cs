namespace Metaspatial.Contracts.Operations;

// ── Procurement ─────────────────────────────────────────────────────────────────────────────────────────

/// <summary>A supplier and its record. OnTimeRate is smoothed towards 80% while the record is short (see SourcingModel).</summary>
public sealed record SupplierScorecardDto(Guid Id, string Code, string Name, string City, IReadOnlyList<string> Categories, int LeadTimeDays,
    decimal PriceIndex, double DistanceToHubKm, int Orders, int Delivered, int OnTime, decimal OnTimeRate, double? AverageDelayHours, int OpenOrders,
    decimal Spend, DateTimeOffset? LastDelivery);

public sealed record CreateRfqRequest(Guid ProductId, Guid WarehouseId, int Units, double NeededInDays, string? Note = null);

public sealed record RfqSummaryDto(Guid Id, string Number, string Status, Guid ProductId, string Sku, string ProductName, string Category,
    Guid WarehouseId, string WarehouseCode, int Units, DateTimeOffset IssuedAt, DateTimeOffset NeededBy, int QuoteCount, decimal? BestLandedTotal,
    string? AwardedSupplier, string? PurchaseOrderNumber, string CreatedBy, DateTimeOffset CreatedAt);

/// <summary>
/// A quote as it stands now: the promised date counts the lead time from the current simulation time, because that is when an
/// award would place the order.
/// </summary>
public sealed record QuoteDto(Guid Id, Guid SupplierId, string SupplierCode, string SupplierName, string City, decimal UnitPrice, decimal GoodsTotal,
    decimal Freight, decimal LandedTotal, decimal LandedUnitCost, int LeadTimeHours, DateTimeOffset PromisedBy, bool MeetsNeedBy, decimal OnTimeRate,
    decimal RiskAdjustedCost, bool Recommended, bool Awarded);

public sealed record RfqPermissionsDto(bool CanAward, string? AwardBlockedReason, bool CanCancel, decimal ApprovalLimit);

public sealed record RfqDetailDto(RfqSummaryDto Rfq, string? Note, decimal StandardUnitCost, DateTimeOffset SimulationTime, IReadOnlyList<QuoteDto> Quotes,
    string Recommendation, string? AwardedBy, DateTimeOffset? AwardedAt, RfqPermissionsDto Permissions);

public sealed record AwardRequest(Guid QuoteId);

/// <summary>Status: Open | Overdue (open past the promised date) | Received | ReceivedLate. The real arrival of an open order is never shown.</summary>
public sealed record PurchaseOrderDto(Guid Id, string Number, string Source, string? SupplierCode, string? SupplierName, Guid ProductId, string Sku,
    string ProductName, string WarehouseCode, int Units, decimal? UnitPrice, decimal GoodsCost, decimal FreightCost, decimal TotalCost,
    decimal LandedUnitCost, decimal StandardUnitCost, decimal VariancePct, DateTimeOffset OrderedAt, DateTimeOffset PromisedArrival, string Status,
    DateTimeOffset? ReceivedAt, double? DelayHours, string? RfqNumber, DateTimeOffset? CancelledAt = null, bool CanReceive = false, bool CanCancel = false);

// ── Logistics ───────────────────────────────────────────────────────────────────────────────────────────

public sealed record FleetVehicleDto(Guid Id, string Registration, string Type, decimal CapacityM3, decimal CostPerKm, string Status,
    string? LocationCode, string HomeCode, DateTimeOffset? ReturnsAt, string? Assignment, bool Free);

public sealed record LogisticsShipmentDto(Guid Id, string Number, string OriginCode, string DestinationCode, Guid LaneId, string VehicleRegistration,
    string Status, DateTimeOffset PlannedDeparture, DateTimeOffset? DepartedAt, DateTimeOffset Eta, DateTimeOffset? DeliveredAt, int Units,
    decimal Value, decimal LoadM3, decimal LoadShare, decimal TripCost, bool CanCancel, bool CanDepart = false, bool CanDeliver = false,
    bool CanTrack = false, Tracking.TrackingStatusDto? Tracking = null);

public sealed record LaneSummaryDto(Guid Id, Guid OriginWarehouseId, string OriginCode, Guid DestinationWarehouseId, string DestinationCode,
    string Corridor, decimal DistanceKm, decimal TransitHours, decimal Toll, bool Closed, int ActiveShipments, decimal TripCostLargestTruck);

public sealed record LogisticsOverviewDto(DateTimeOffset SimulationTime, IReadOnlyList<FleetVehicleDto> Vehicles, IReadOnlyList<LaneSummaryDto> Lanes,
    IReadOnlyList<LogisticsShipmentDto> OpenShipments, IReadOnlyList<LogisticsShipmentDto> RecentShipments, bool CanDispatch, bool IsLive = false);

public sealed record DispatchableStockDto(Guid ProductId, string Sku, string ProductName, string Category, int Available, int Queued, int Dispatchable,
    decimal UnitVolumeM3, decimal DaysOfCover);

public sealed record DispatchOptionsDto(Guid WarehouseId, string Code, IReadOnlyList<FleetVehicleDto> FreeVehicles, IReadOnlyList<DispatchableStockDto> Stock,
    IReadOnlyList<LaneSummaryDto> Lanes);

public sealed record DispatchLineDto(Guid ProductId, int Units);

public sealed record DispatchRequest(Guid OriginWarehouseId, Guid DestinationWarehouseId, Guid VehicleId, double DepartInHours,
    IReadOnlyList<DispatchLineDto> Lines, string? Note = null);

// ── Finance ─────────────────────────────────────────────────────────────────────────────────────────────

public sealed record FinanceKpisDto(decimal ProcurementSpend, decimal InboundFreight, decimal LandedCostVariance, decimal TransportCost,
    decimal LostMargin, decimal InventoryValue, decimal InventoryInTransit, decimal CarryingCostPerDay);

public sealed record SpendLineDto(string Key, string Label, decimal Amount, int Count);

public sealed record SiteInventoryDto(string Code, string Name, decimal Value, decimal CarryingCostPerDay, decimal LostMargin);

public sealed record FinanceSummaryDto(DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, FinanceKpisDto Kpis, IReadOnlyList<SpendLineDto> SpendBySupplier,
    IReadOnlyList<SpendLineDto> SpendByCategory, IReadOnlyList<SpendLineDto> TransportByLane, IReadOnlyList<SiteInventoryDto> Sites,
    IReadOnlyList<PurchaseOrderDto> LandedCosts, IReadOnlyList<string> Assumptions);

// ── Live purchase orders ────────────────────────────────────────────────────────────────────────────────

/// <summary>Places a purchase order in a live workspace. SupplierId is optional (a one-off purchase); PromisedArrival is the supplier's date.</summary>
public sealed record PlaceOrderRequest(Guid WarehouseId, Guid ProductId, Guid? SupplierId, int Units, decimal UnitPrice, decimal Freight,
    DateTimeOffset PromisedArrival);

/// <summary>Records the delivery of a purchase order. ReceivedAt defaults to now.</summary>
public sealed record ReceiveOrderRequest(DateTimeOffset? ReceivedAt = null, string? Note = null);
