using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Inventory;

/// <summary>A product category the workspace defines (e.g. "Televisions", "Frozen foods"). Products, supplier ranges and storage zones refer to it by name.</summary>
public sealed class Category : Entity, IWorkspaceScoped
{
    public const int MaxNameLength = 32;
    public const int MaxDescriptionLength = 200;
    private Category() { }

    public Category(Guid workspaceId, string name, string? description = null)
    {
        WorkspaceId = workspaceId;
        Name = Guard.Text(name, "Category name", MaxNameLength);
        Description = Guard.OptionalText(description, "Description", MaxDescriptionLength);
    }

    public Guid WorkspaceId { get; private set; }
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }

    public void Update(string name, string? description)
    {
        Name = Guard.Text(name, "Category name", MaxNameLength);
        Description = Guard.OptionalText(description, "Description", MaxDescriptionLength);
    }
}

public sealed class Product : Entity, IWorkspaceScoped
{
    public const int MaxSkuLength = 32;
    public const int MaxNameLength = 200;
    private Product() { }

    public Product(Guid workspaceId, string sku, string name, string category, decimal unitCost, decimal unitPrice,
        decimal unitVolumeM3, decimal unitWeightKg)
    {
        WorkspaceId = workspaceId;
        Sku = Guard.Code(sku, "SKU", MaxSkuLength, upper: false);
        Update(name, category, unitCost, unitPrice, unitVolumeM3, unitWeightKg);
    }

    public void Update(string name, string category, decimal unitCost, decimal unitPrice, decimal unitVolumeM3, decimal unitWeightKg)
    {
        if (unitCost <= 0 || unitPrice <= 0) throw new DomainException("Cost and price must be positive.");
        if (unitVolumeM3 <= 0) throw new DomainException("Unit volume must be positive.");
        Name = Guard.Text(name, "Product name", MaxNameLength);
        Category = Guard.Text(category, "Category", Inventory.Category.MaxNameLength);
        UnitCost = Guard.Positive(unitCost, "Unit cost", 1_000_000_000m);
        UnitPrice = Guard.Positive(unitPrice, "Selling price", 1_000_000_000m);
        UnitVolumeM3 = Guard.Positive(unitVolumeM3, "Unit volume (m³)", 100m);
        UnitWeightKg = Guard.NonNegative(unitWeightKg, "Unit weight (kg)", 100_000m);
    }

    public void SetCategory(string category) => Category = Guard.Text(category, "Category", Inventory.Category.MaxNameLength);

    public Guid WorkspaceId { get; private set; }
    public string Sku { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Category { get; private set; } = "";
    public decimal UnitCost { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal UnitVolumeM3 { get; private set; }
    public decimal UnitWeightKg { get; private set; }
}

public enum StockStatus { Healthy, Low, Critical, Stockout }

/// <summary>Stock of one product at one warehouse, with its replenishment policy.</summary>
public sealed class InventoryBalance : Entity, IWorkspaceScoped
{
    private InventoryBalance() { }

    public InventoryBalance(Guid workspaceId, Guid warehouseId, Guid productId, int onHand, int safetyStock, int reorderPoint,
        decimal averageDailyDemand)
    {
        if (onHand < 0) throw new DomainException("On-hand quantity cannot be negative.");
        if (reorderPoint < safetyStock) throw new DomainException("Reorder point must be at or above safety stock.");
        WorkspaceId = workspaceId;
        WarehouseId = warehouseId;
        ProductId = productId;
        OnHand = onHand;
        SafetyStock = safetyStock;
        ReorderPoint = reorderPoint;
        AverageDailyDemand = averageDailyDemand;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public Guid ProductId { get; private set; }
    public Product? Product { get; private set; }
    public int OnHand { get; private set; }
    public int Reserved { get; private set; }
    public int SafetyStock { get; private set; }
    public int ReorderPoint { get; private set; }
    public decimal AverageDailyDemand { get; private set; }

    /// <summary>Cumulative customer demand that could not be served from this position (lost sales, units).</summary>
    public int LostDemandUnits { get; private set; }

    /// <summary>Serves customer demand from available stock; unmet units are recorded as lost sales. Returns units served.</summary>
    public int ConsumeDemand(int units)
    {
        if (units < 0) throw new DomainException("Demand cannot be negative.");
        var served = Math.Min(units, Available);
        OnHand -= served;
        LostDemandUnits += units - served;
        return served;
    }

    /// <summary>Issues up to the requested quantity for dispatch; returns the units actually issued.</summary>
    public int Issue(int units)
    {
        if (units < 0) throw new DomainException("Issue quantity cannot be negative.");
        var issued = Math.Min(units, Available);
        OnHand -= issued;
        return issued;
    }

    public void Receive(int units)
    {
        if (units <= 0) throw new DomainException("Received quantity must be positive.");
        OnHand += units;
    }

    public void Restore(int onHand, int reserved, int lostDemandUnits)
    {
        if (onHand < 0 || reserved < 0 || reserved > onHand || lostDemandUnits < 0) throw new DomainException("Invalid baseline stock state.");
        OnHand = onHand;
        Reserved = reserved;
        LostDemandUnits = lostDemandUnits;
    }

    /// <summary>Recreates a position exactly as captured in a checkpoint (same identity).</summary>
    public static InventoryBalance FromSnapshot(Guid id, Guid workspaceId, Guid warehouseId, Guid productId, int onHand, int reserved, int safetyStock,
        int reorderPoint, decimal averageDailyDemand, int lostDemandUnits)
    {
        var b = new InventoryBalance(workspaceId, warehouseId, productId, onHand, safetyStock, reorderPoint, averageDailyDemand) { Id = id };
        b.Restore(onHand, reserved, lostDemandUnits);
        return b;
    }

    /// <summary>A position with no stock yet, created when a policy is set or the first movement is recorded.</summary>
    public static InventoryBalance Empty(Guid workspaceId, Guid warehouseId, Guid productId) => new(workspaceId, warehouseId, productId, 0, 0, 0, 0);

    /// <summary>Sets the replenishment policy: alert below the safety stock, reorder at or below the reorder point.</summary>
    public void SetPolicy(int safetyStock, int reorderPoint)
    {
        if (safetyStock < 0) throw new DomainException("Safety stock cannot be negative.");
        if (reorderPoint < safetyStock) throw new DomainException("The reorder point must be at or above the safety stock.");
        if (reorderPoint > 100_000_000) throw new DomainException("The reorder point is unrealistically large.");
        SafetyStock = safetyStock;
        ReorderPoint = reorderPoint;
    }

    /// <summary>The demand rate, derived from recorded sales in a live workspace.</summary>
    public void SetDemandRate(decimal unitsPerDay)
    {
        if (unitsPerDay < 0) throw new DomainException("Demand cannot be negative.");
        AverageDailyDemand = Math.Round(unitsPerDay, 3);
    }

    /// <summary>Applies a recorded stock change; on-hand can never fall below what is reserved or below zero.</summary>
    public void Apply(int delta)
    {
        var next = OnHand + delta;
        if (next < 0) throw new DomainException($"That would take stock below zero (on hand {OnHand:N0}, change {delta:N0}).");
        if (next < Reserved) throw new DomainException($"{Reserved:N0} units are reserved; on hand cannot fall below that.");
        OnHand = next;
    }

    public int Available => Math.Max(0, OnHand - Reserved);

    public static StockStatus Classify(int available, int safetyStock, int reorderPoint) =>
        available <= 0 ? StockStatus.Stockout
        : available < safetyStock ? StockStatus.Critical
        : available <= reorderPoint ? StockStatus.Low
        : StockStatus.Healthy;

    public StockStatus Status => Classify(Available, SafetyStock, ReorderPoint);

    /// <summary>Days until stock runs out at the current demand rate (null when there is no demand).</summary>
    public decimal? DaysOfCover => AverageDailyDemand <= 0 ? null : Math.Round(Available / AverageDailyDemand, 1);
}
