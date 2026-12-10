namespace Metaspatial.Contracts.MasterData;

// Master data: what the network is made of. Codes (site code, SKU, supplier code, registration) identify a record and
// cannot be changed after creation; CSV imports match existing records on them and update instead of duplicating.

public sealed record MasterDataSummaryDto(int Categories, int Sites, int Zones, int Lanes, int Vehicles, int Products, int Suppliers,
    int StockPolicies, bool CanManage);

public sealed record CategoryDto(Guid Id, string Name, string? Description, int Products, int Suppliers);
public sealed record CategoryRequest(string Name, string? Description);

public sealed record ZoneMasterDto(Guid Id, string Code, string Name, string Kind, decimal CapacityM3, string? Category);
public sealed record ZoneRequest(string Code, string Name, string Kind, decimal CapacityM3, string? Category);

public sealed record SiteDto(Guid Id, string Code, string Name, string City, string Kind, double Latitude, double Longitude, decimal CapacityM3,
    int DockCount, IReadOnlyList<ZoneMasterDto> Zones, int Positions, int Vehicles, int Lanes);
public sealed record SiteRequest(string Code, string Name, string City, string Kind, double Latitude, double Longitude, decimal CapacityM3, int DockCount);

public sealed record LaneMasterDto(Guid Id, Guid OriginWarehouseId, string OriginCode, Guid DestinationWarehouseId, string DestinationCode,
    string Corridor, decimal DistanceKm, decimal TransitHours, decimal TollPerTrip);
public sealed record LaneRequest(Guid OriginWarehouseId, Guid DestinationWarehouseId, string Corridor, decimal DistanceKm, decimal TransitHours,
    decimal TollPerTrip);

public sealed record VehicleMasterDto(Guid Id, string Registration, string Type, decimal CapacityM3, decimal CapacityKg, decimal CostPerKm,
    Guid HomeWarehouseId, string HomeCode, string Status);
public sealed record VehicleRequest(string Registration, string Type, decimal CapacityM3, decimal CapacityKg, decimal CostPerKm, Guid HomeWarehouseId);

public sealed record ProductMasterDto(Guid Id, string Sku, string Name, string Category, decimal UnitCost, decimal UnitPrice, decimal UnitVolumeM3,
    decimal UnitWeightKg);
public sealed record ProductRequest(string Sku, string Name, string Category, decimal UnitCost, decimal UnitPrice, decimal UnitVolumeM3,
    decimal UnitWeightKg);

public sealed record SupplierMasterDto(Guid Id, string Code, string Name, string City, double? Latitude, double? Longitude,
    IReadOnlyList<string> Categories, int LeadTimeDays);
public sealed record SupplierRequest(string Code, string Name, string City, double? Latitude, double? Longitude, IReadOnlyList<string> Categories,
    int LeadTimeDays);

public sealed record StockPolicyDto(Guid Id, Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, string ProductName, int OnHand,
    int SafetyStock, int ReorderPoint, decimal AverageDailyDemand);
public sealed record StockPolicyRequest(Guid WarehouseId, Guid ProductId, int SafetyStock, int ReorderPoint);

// ── CSV import ──────────────────────────────────────────────────────────────────────────────────────────

/// <summary>A column of an import file. Headers are matched case-insensitively; spaces and underscores are interchangeable.</summary>
public sealed record ImportColumnDto(string Name, bool Required, string Description, string Example);

public sealed record ImportKindDto(string Kind, string Label, string Description, string MatchedOn, IReadOnlyList<ImportColumnDto> Columns);

public sealed record ImportErrorDto(int Row, string Message);

/// <summary>
/// The outcome of an import. Rows are checked first; if any row has an error nothing is saved (Applied = false), so a file
/// can be corrected and imported again. A dry run checks without saving.
/// </summary>
public sealed record ImportResultDto(string Kind, bool DryRun, bool Applied, int Rows, int Created, int Updated, IReadOnlyList<ImportErrorDto> Errors);
