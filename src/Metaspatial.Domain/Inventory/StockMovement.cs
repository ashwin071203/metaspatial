using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Inventory;

/// <summary>
/// Opening: the stock a site starts with. Receipt: goods received (from a purchase order or otherwise). Sale: goods sold or
/// issued to customers. TransferOut/TransferIn: goods leaving and arriving at a site on a shipment. Adjustment: a correction
/// with a reason (damage, loss, found stock). Count: a physical count that resets on-hand to what was counted.
/// </summary>
public enum StockMovementKind { Opening, Receipt, Sale, TransferOut, TransferIn, Adjustment, Count }

/// <summary>
/// One recorded stock event in the ledger. <see cref="Quantity"/> is what happened (units received, sold, counted…);
/// <see cref="Delta"/> is the change it made to on-hand. Imported sales history records demand only, so its delta is zero.
/// Movements are never edited or deleted; a mistake is corrected with an adjustment or a count.
/// </summary>
public sealed class StockMovement : Entity, IWorkspaceScoped
{
    public const int MaxReferenceLength = 64;
    public const int MaxNoteLength = 300;
    private StockMovement() { }

    public StockMovement(Guid workspaceId, Guid warehouseId, Guid productId, StockMovementKind kind, int quantity, int delta, int balanceAfter,
        DateTimeOffset occurredAt, DateTimeOffset recordedAt, string? reference, string? note, Guid? recordedByUserId, string recordedByName,
        string? sourceType = null, Guid? sourceId = null)
    {
        if (quantity < 0) throw new DomainException("A movement quantity cannot be negative.");
        if (balanceAfter < 0) throw new DomainException("Stock cannot fall below zero.");
        if (kind is StockMovementKind.Adjustment && string.IsNullOrWhiteSpace(note)) throw new DomainException("Give a reason for the adjustment.");
        WorkspaceId = workspaceId;
        WarehouseId = warehouseId;
        ProductId = productId;
        Kind = kind;
        Quantity = quantity;
        Delta = delta;
        BalanceAfter = balanceAfter;
        OccurredAt = occurredAt;
        RecordedAt = recordedAt;
        Reference = Guard.OptionalText(reference, "Reference", MaxReferenceLength);
        Note = Guard.OptionalText(note, "Note", MaxNoteLength);
        RecordedByUserId = recordedByUserId;
        RecordedByName = recordedByName;
        SourceType = sourceType;
        SourceId = sourceId;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public Guid ProductId { get; private set; }
    public StockMovementKind Kind { get; private set; }
    public int Quantity { get; private set; }
    public int Delta { get; private set; }
    public int BalanceAfter { get; private set; }
    /// <summary>When it happened (may be in the past for imported history).</summary>
    public DateTimeOffset OccurredAt { get; private set; }
    /// <summary>When it was entered.</summary>
    public DateTimeOffset RecordedAt { get; private set; }
    public string? Reference { get; private set; }
    public string? Note { get; private set; }
    public Guid? RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = "";
    /// <summary>What produced it: PurchaseOrder, Shipment, Import or null for a manual entry.</summary>
    public string? SourceType { get; private set; }
    public Guid? SourceId { get; private set; }
}
