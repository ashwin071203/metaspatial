namespace Metaspatial.Contracts.Network;

public sealed record WarehouseSummaryDto(Guid Id, string Code, string Name, string City, string Kind, double Latitude, double Longitude,
    decimal CapacityM3, decimal UsedM3, decimal Utilization, decimal InventoryValue, int SkuCount, int LowCount, int CriticalCount,
    int StockoutCount, int DockCount, string Health);

public sealed record LaneDto(Guid Id, Guid OriginWarehouseId, Guid DestinationWarehouseId, string Corridor, decimal DistanceKm,
    decimal TransitHours, bool IsDisrupted, int ActiveShipments);

public sealed record VehicleDto(Guid Id, string Registration, string Type, decimal CapacityM3, decimal CostPerKm, string Status,
    Guid? CurrentWarehouseId, Guid HomeWarehouseId);

public sealed record ShipmentDto(Guid Id, string Number, Guid OriginWarehouseId, Guid DestinationWarehouseId, Guid LaneId, Guid VehicleId,
    string VehicleRegistration, string Status, DateTimeOffset? DepartedAt, DateTimeOffset Eta, double Progress, int Units,
    decimal Value, decimal LoadM3, Tracking.GpsFixDto? Gps = null);

public sealed record NetworkSnapshotDto(DateTimeOffset SimulationTime, IReadOnlyList<WarehouseSummaryDto> Warehouses,
    IReadOnlyList<LaneDto> Lanes, IReadOnlyList<VehicleDto> Vehicles, IReadOnlyList<ShipmentDto> Shipments);

public sealed record ZoneDto(Guid Id, string Code, string Name, string Kind, string? Category, decimal CapacityM3, decimal UsedM3,
    decimal Utilization, int SkuCount, int AtRiskCount);

public sealed record WarehouseDetailDto(WarehouseSummaryDto Summary, IReadOnlyList<ZoneDto> Zones,
    IReadOnlyList<Inventory.InventoryRowDto> AtRisk, IReadOnlyList<ShipmentDto> Inbound, IReadOnlyList<ShipmentDto> Outbound,
    IReadOnlyList<VehicleDto> VehiclesOnSite);
