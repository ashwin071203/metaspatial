using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;

namespace Metaspatial.Domain.Procurement;

/// <summary>
/// A supplier. In a simulated workspace <see cref="Reliability"/> is the hidden chance it delivers by the promised date; buyers
/// never see it directly, only the on-time record it produces (the scorecard). In a live workspace the record comes from real
/// receipts and Reliability is unused.
/// </summary>
public sealed class Supplier : Entity, IWorkspaceScoped
{
    public const int MaxCodeLength = 16;
    private Supplier() { }

    public Supplier(Guid workspaceId, string code, string name, string city, double? latitude, double? longitude, IEnumerable<string> categories,
        int leadTimeDays, decimal priceIndex = 1m, decimal reliability = 1m)
    {
        if (priceIndex is < 0.5m or > 2m) throw new DomainException("Supplier price index must be between 0.5 and 2.");
        if (reliability is < 0 or > 1) throw new DomainException("Reliability is a probability between 0 and 1.");
        WorkspaceId = workspaceId;
        Code = Guard.Code(code, "Supplier code", MaxCodeLength);
        PriceIndex = priceIndex;
        Reliability = reliability;
        Update(name, city, latitude, longitude, categories, leadTimeDays);
    }

    public void Update(string name, string city, double? latitude, double? longitude, IEnumerable<string> categories, int leadTimeDays)
    {
        if (leadTimeDays is < 1 or > 60) throw new DomainException("Supplier lead time must be between 1 and 60 days.");
        if (latitude is null != longitude is null) throw new DomainException("Give both latitude and longitude, or neither.");
        if (latitude is { } lat && longitude is { } lon) Guard.Coordinates(lat, lon);
        Name = Guard.Text(name, "Supplier name", 120);
        City = Guard.Text(city, "City", 80);
        Latitude = latitude;
        Longitude = longitude;
        Categories = categories.Select(c => Guard.Text(c, "Category", Inventory.Category.MaxNameLength))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
        if (Categories.Count == 0) throw new DomainException("A supplier must supply at least one category.");
        LeadTimeDays = leadTimeDays;
    }

    public Guid WorkspaceId { get; private set; }
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string City { get; private set; } = "";
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public List<string> Categories { get; private set; } = [];
    /// <summary>Quoted production/processing lead time before goods leave the supplier.</summary>
    public int LeadTimeDays { get; private set; }
    /// <summary>List price relative to the product's standard cost (1.00 = at standard).</summary>
    public decimal PriceIndex { get; private set; }
    public decimal Reliability { get; private set; }

    public void RenameCategory(string from, string to)
    {
        Categories = Categories.Select(c => c.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : c)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool Supplies(string category) => Categories.Contains(category, StringComparer.OrdinalIgnoreCase);
}

public enum RfqStatus { Open, Awarded, Cancelled }

/// <summary>A request for quotation for one product, quantity and destination site. Quotes are collected when it is issued.</summary>
public sealed class Rfq : Entity, IWorkspaceScoped
{
    public const int MaxNoteLength = 500;
    private Rfq() { }

    public Rfq(Guid workspaceId, string number, Guid productId, Guid warehouseId, int units, DateTimeOffset issuedAt, DateTimeOffset neededBy, string? note,
        Guid createdByUserId, string createdByName)
    {
        if (units <= 0) throw new DomainException("An RFQ needs a positive quantity.");
        if (units > 1_000_000) throw new DomainException("That quantity is beyond what a single RFQ can cover.");
        if (neededBy <= issuedAt) throw new DomainException("The need-by date must be after the current simulation time.");
        if (neededBy > issuedAt.AddDays(90)) throw new DomainException("The need-by date must be within 90 days.");
        WorkspaceId = workspaceId;
        Number = number;
        ProductId = productId;
        WarehouseId = warehouseId;
        Units = units;
        IssuedAt = issuedAt;
        NeededBy = neededBy;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, MaxNoteLength)];
        CreatedByUserId = createdByUserId;
        CreatedByName = createdByName;
        CreatedAt = DateTimeOffset.UtcNow;
        Status = RfqStatus.Open;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public Guid ProductId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public int Units { get; private set; }
    /// <summary>Simulation time the RFQ was issued.</summary>
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset NeededBy { get; private set; }
    public string? Note { get; private set; }
    public RfqStatus Status { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public List<RfqQuote> Quotes { get; private set; } = [];
    public Guid? AwardedQuoteId { get; private set; }
    public Guid? PurchaseOrderId { get; private set; }
    public string? AwardedByName { get; private set; }
    public DateTimeOffset? AwardedAt { get; private set; }

    public RfqQuote AddQuote(Guid supplierId, decimal unitPrice, decimal freight, int leadTimeHours, bool recommended, decimal riskAdjustedCost)
    {
        if (Status != RfqStatus.Open) throw new DomainException($"{Number} is no longer open.");
        var q = new RfqQuote(Id, supplierId, unitPrice, freight, leadTimeHours, recommended, riskAdjustedCost);
        Quotes.Add(q);
        return q;
    }

    public void Award(Guid quoteId, Guid purchaseOrderId, string awardedByName, DateTimeOffset at)
    {
        if (Status != RfqStatus.Open) throw new DomainException($"{Number} is {Status.ToString().ToLowerInvariant()}; it can no longer be awarded.");
        if (Quotes.All(q => q.Id != quoteId)) throw new DomainException("That quote does not belong to this RFQ.");
        Status = RfqStatus.Awarded;
        AwardedQuoteId = quoteId;
        PurchaseOrderId = purchaseOrderId;
        AwardedByName = awardedByName;
        AwardedAt = at;
    }

    public void Cancel()
    {
        if (Status != RfqStatus.Open) throw new DomainException($"{Number} is {Status.ToString().ToLowerInvariant()}; only open RFQs can be cancelled.");
        Status = RfqStatus.Cancelled;
    }

    /// <summary>Undoes an award made after a restored checkpoint (its purchase order no longer exists).</summary>
    public void RevertAward()
    {
        if (Status != RfqStatus.Awarded) return;
        Status = RfqStatus.Open;
        AwardedQuoteId = null;
        PurchaseOrderId = null;
        AwardedByName = null;
        AwardedAt = null;
    }
}

/// <summary>A supplier's (simulated) response to an RFQ. Lead time counts from the moment the order is placed.</summary>
public sealed class RfqQuote : Entity
{
    private RfqQuote() { }

    internal RfqQuote(Guid rfqId, Guid supplierId, decimal unitPrice, decimal freight, int leadTimeHours, bool recommended, decimal riskAdjustedCost)
    {
        if (unitPrice <= 0 || freight < 0) throw new DomainException("A quote needs a positive price and non-negative freight.");
        if (leadTimeHours < 1) throw new DomainException("A quote needs a lead time.");
        RfqId = rfqId;
        SupplierId = supplierId;
        UnitPrice = unitPrice;
        Freight = freight;
        LeadTimeHours = leadTimeHours;
        Recommended = recommended;
        RiskAdjustedCost = riskAdjustedCost;
    }

    public Guid RfqId { get; private set; }
    public Guid SupplierId { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Freight { get; private set; }
    public int LeadTimeHours { get; private set; }
    public bool Recommended { get; private set; }
    /// <summary>Landed total inflated by the supplier's observed late-delivery rate; the basis of the recommendation.</summary>
    public decimal RiskAdjustedCost { get; private set; }
}
