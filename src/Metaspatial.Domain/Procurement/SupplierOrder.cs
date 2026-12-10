using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Procurement;

public enum SupplierOrderStatus { Open, Received, Cancelled }

/// <summary>
/// A simulated purchase order delivered by a supplier directly to a site: a spot purchase from an approved proposal, or an
/// award from an RFQ. The simulation engine receives it into stock at <see cref="ExpectedArrival"/>, which is when it really
/// arrives; buyers see <see cref="PromisedArrival"/>, and a later arrival is reported as late.
/// </summary>
public sealed class SupplierOrder : Entity, IWorkspaceScoped
{
    private SupplierOrder() { }

    public SupplierOrder(Guid workspaceId, string number, Guid warehouseId, Guid productId, int units, decimal totalCost,
        DateTimeOffset orderedAt, DateTimeOffset expectedArrival, Guid? proposalId, Guid? supplierId = null)
    {
        if (units <= 0) throw new DomainException("A supplier order needs a positive quantity.");
        if (totalCost < 0) throw new DomainException("A supplier order cannot have a negative cost.");
        if (expectedArrival <= orderedAt) throw new DomainException("Expected arrival must be after the order time.");
        WorkspaceId = workspaceId;
        Number = number;
        WarehouseId = warehouseId;
        ProductId = productId;
        Units = units;
        TotalCost = totalCost;
        GoodsCost = totalCost;
        OrderedAt = orderedAt;
        ExpectedArrival = expectedArrival;
        PromisedArrival = expectedArrival;
        ProposalId = proposalId;
        SupplierId = supplierId;
        Status = SupplierOrderStatus.Open;
    }

    /// <summary>A purchase order awarded from a supplier's quote.</summary>
    public static SupplierOrder FromQuote(Guid workspaceId, string number, Guid warehouseId, Guid productId, int units, Guid supplierId, Guid rfqId,
        decimal unitPrice, decimal freight, DateTimeOffset orderedAt, DateTimeOffset promisedArrival, DateTimeOffset actualArrival)
    {
        if (unitPrice <= 0 || freight < 0) throw new DomainException("A purchase order needs a positive price and non-negative freight.");
        if (actualArrival < promisedArrival) throw new DomainException("A supplier never delivers before its promised date in this simulation.");
        var goods = Math.Round(unitPrice * units, 2);
        var o = new SupplierOrder(workspaceId, number, warehouseId, productId, units, goods + freight, orderedAt, actualArrival, null)
        {
            SupplierId = supplierId, RfqId = rfqId, UnitPrice = unitPrice, GoodsCost = goods, FreightCost = freight, PromisedArrival = promisedArrival,
        };
        return o;
    }

    /// <summary>
    /// A purchase order placed by a buyer in a live workspace. Nothing receives it automatically: it stays open until someone
    /// records the delivery (or cancels it), so its expected arrival is simply the promised date.
    /// </summary>
    public static SupplierOrder Place(Guid workspaceId, string number, Guid warehouseId, Guid productId, int units, Guid? supplierId,
        decimal unitPrice, decimal freight, DateTimeOffset orderedAt, DateTimeOffset promisedArrival)
    {
        if (unitPrice <= 0) throw new DomainException("Give a positive unit price.");
        if (freight < 0) throw new DomainException("Freight cannot be negative.");
        if (units > 10_000_000) throw new DomainException("The quantity is unrealistically large.");
        if (promisedArrival <= orderedAt) throw new DomainException("The promised delivery date must be after the order date.");
        var goods = Math.Round(unitPrice * units, 2);
        return new SupplierOrder(workspaceId, number, warehouseId, productId, units, goods + freight, orderedAt, promisedArrival, null)
        {
            SupplierId = supplierId, UnitPrice = unitPrice, GoodsCost = goods, FreightCost = freight,
        };
    }

    /// <summary>A purchase order received before the simulation started (supplier history for scorecards).</summary>
    public static SupplierOrder History(Guid workspaceId, string number, Guid warehouseId, Guid productId, int units, Guid supplierId,
        decimal unitPrice, decimal freight, DateTimeOffset orderedAt, DateTimeOffset promisedArrival, DateTimeOffset receivedAt)
    {
        var o = FromQuote(workspaceId, number, warehouseId, productId, units, supplierId, Guid.Empty, unitPrice, freight, orderedAt, promisedArrival, receivedAt);
        o.RfqId = null;
        o.MarkReceived(receivedAt);
        return o;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public Guid WarehouseId { get; private set; }
    public Guid ProductId { get; private set; }
    public int Units { get; private set; }
    /// <summary>Goods plus freight.</summary>
    public decimal TotalCost { get; private set; }
    public decimal GoodsCost { get; private set; }
    public decimal FreightCost { get; private set; }
    /// <summary>Quoted unit price (null for spot purchases, which are costed as a total).</summary>
    public decimal? UnitPrice { get; private set; }
    public DateTimeOffset OrderedAt { get; private set; }
    /// <summary>When the goods actually arrive (the engine receives them then).</summary>
    public DateTimeOffset ExpectedArrival { get; private set; }
    /// <summary>When the supplier promised them.</summary>
    public DateTimeOffset PromisedArrival { get; private set; }
    public Guid? ProposalId { get; private set; }
    public Guid? SupplierId { get; private set; }
    public Guid? RfqId { get; private set; }
    public SupplierOrderStatus Status { get; private set; }
    public DateTimeOffset? ReceivedAt { get; private set; }

    public bool IsLate => ExpectedArrival > PromisedArrival;

    /// <summary>Recreates an order exactly as captured in a checkpoint (same identity and number).</summary>
    public static SupplierOrder FromSnapshot(Guid id, Guid workspaceId, string number, Guid warehouseId, Guid productId, int units, decimal totalCost,
        DateTimeOffset orderedAt, DateTimeOffset expectedArrival, Guid? proposalId, Guid? supplierId = null, Guid? rfqId = null, decimal? unitPrice = null,
        decimal? goodsCost = null, decimal freightCost = 0, DateTimeOffset? promisedArrival = null) =>
        new(workspaceId, number, warehouseId, productId, units, totalCost, orderedAt, expectedArrival, proposalId)
        {
            Id = id, SupplierId = supplierId, RfqId = rfqId, UnitPrice = unitPrice, GoodsCost = goodsCost ?? totalCost - freightCost, FreightCost = freightCost,
            PromisedArrival = promisedArrival ?? expectedArrival,
        };

    /// <summary>Puts a received order back to open (restoring a checkpoint taken before it arrived).</summary>
    public void Reopen() { Status = SupplierOrderStatus.Open; ReceivedAt = null; }

    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>Called off before delivery; no stock moves.</summary>
    public void Cancel(DateTimeOffset at)
    {
        if (Status != SupplierOrderStatus.Open) throw new DomainException($"{Number} is {Status.ToString().ToLowerInvariant()}; only open orders can be cancelled.");
        Status = SupplierOrderStatus.Cancelled;
        CancelledAt = at;
    }

    public void MarkReceived(DateTimeOffset at)
    {
        if (Status == SupplierOrderStatus.Cancelled) throw new DomainException($"{Number} was cancelled.");
        if (Status == SupplierOrderStatus.Received) throw new DomainException($"{Number} has already been received.");
        Status = SupplierOrderStatus.Received;
        ReceivedAt = at;
    }
}
