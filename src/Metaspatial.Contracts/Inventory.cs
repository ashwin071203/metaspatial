namespace Metaspatial.Contracts.Inventory;

public sealed record InventoryRowDto(Guid BalanceId, Guid WarehouseId, string WarehouseCode, string City, Guid ProductId, string Sku,
    string ProductName, string Category, int OnHand, int Reserved, int Available, int SafetyStock, int ReorderPoint,
    decimal AverageDailyDemand, decimal? DaysOfCover, string Status, decimal UnitCost, decimal Value);

public sealed record InventoryQuery(Guid? WarehouseId = null, string? Category = null, string? Status = null, string? Search = null,
    string? Sort = null, int Page = 1, int PageSize = 50);

/// <summary>One entry in the stock ledger.</summary>
public sealed record StockMovementDto(Guid Id, Guid WarehouseId, string WarehouseCode, Guid ProductId, string Sku, string ProductName, string Kind,
    int Quantity, int Delta, int BalanceAfter, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string? Reference, string? Note,
    string RecordedBy, string? SourceType, Guid? SourceId);

/// <summary>
/// Records a stock event. Kind is Receipt, Sale, Adjustment or Count. Quantity is the units received, sold or counted; for an
/// adjustment it is the signed change (−5 for five damaged units) and a note is required.
/// </summary>
public sealed record RecordMovementRequest(Guid WarehouseId, Guid ProductId, string Kind, int Quantity, DateTimeOffset? OccurredAt = null,
    string? Reference = null, string? Note = null);

/// <summary>The result of recording a movement: the entry and the position it changed.</summary>
public sealed record RecordedMovementDto(StockMovementDto Movement, InventoryRowDto Position);
