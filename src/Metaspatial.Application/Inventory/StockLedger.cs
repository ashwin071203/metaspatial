using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Inventory;

/// <summary>
/// Posts stock movements in a live workspace: each one changes a position's on-hand and is written to the ledger with the
/// balance it left. Positions are created on first use. Callers hold the workspace lock and save the context.
/// </summary>
public sealed class StockLedger(IAppDbContext db, ITenantContext tenant)
{
    /// <summary>Demand is the units sold over this many trailing days, per day.</summary>
    public const int DemandWindowDays = 28;
    /// <summary>How far back a movement may be dated.</summary>
    public const int MaxBackdateDays = 730;
    /// <summary>Allowance for clocks that run slightly ahead of the server.</summary>
    public static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);

    private readonly Dictionary<(Guid, Guid), InventoryBalance> positions = [];
    private bool preloaded;

    /// <summary>Loads every position once, for imports that touch many.</summary>
    public async Task PreloadAsync(CancellationToken ct)
    {
        if (preloaded) return;
        foreach (var b in await db.InventoryBalances.ToListAsync(ct)) positions.TryAdd((b.WarehouseId, b.ProductId), b);
        preloaded = true;
    }

    /// <summary>The tracked position for a product at a site, created empty if it does not exist yet.</summary>
    public async Task<InventoryBalance> PositionAsync(Guid warehouseId, Guid productId, CancellationToken ct)
    {
        var key = (warehouseId, productId);
        if (positions.TryGetValue(key, out var b)) return b;
        b = preloaded ? null : await db.InventoryBalances.FirstOrDefaultAsync(x => x.WarehouseId == warehouseId && x.ProductId == productId, ct);
        if (b is null)
        {
            b = InventoryBalance.Empty(tenant.RequireWorkspace(), warehouseId, productId);
            db.InventoryBalances.Add(b);
        }
        positions[key] = b;
        return b;
    }

    /// <summary>Checks a movement date: not in the future and not more than two years back.</summary>
    public static DateTimeOffset CheckDate(DateTimeOffset? occurredAt, DateTimeOffset now)
    {
        var at = occurredAt?.ToUniversalTime() ?? now;
        if (at > now + FutureTolerance) throw new DomainException("A movement cannot be dated in the future.");
        if (at < now.AddDays(-MaxBackdateDays)) throw new DomainException($"A movement cannot be dated more than {MaxBackdateDays / 365} years back.");
        return at;
    }

    /// <summary>
    /// Records a movement. Receipt, TransferIn: quantity received. Sale, TransferOut: quantity issued. Count, Opening: the
    /// quantity now on hand. Adjustment: the signed change.
    /// </summary>
    public StockMovement Post(InventoryBalance position, StockMovementKind kind, int quantity, DateTimeOffset occurredAt, DateTimeOffset recordedAt,
        string? reference, string? note, string? sourceType = null, Guid? sourceId = null)
    {
        int delta;
        switch (kind)
        {
            case StockMovementKind.Receipt or StockMovementKind.TransferIn:
                if (quantity <= 0) throw new DomainException("The quantity received must be positive.");
                delta = quantity;
                break;
            case StockMovementKind.Sale or StockMovementKind.TransferOut:
                if (quantity <= 0) throw new DomainException("The quantity must be positive.");
                if (quantity > position.Available)
                    throw new DomainException($"Only {position.Available:N0} units are available; {quantity:N0} cannot be issued.");
                delta = -quantity;
                break;
            case StockMovementKind.Count or StockMovementKind.Opening:
                if (quantity < 0) throw new DomainException("A counted quantity cannot be negative.");
                delta = quantity - position.OnHand;
                break;
            case StockMovementKind.Adjustment:
                if (quantity == 0) throw new DomainException("An adjustment must change the stock (use a negative number to remove units).");
                delta = quantity;
                quantity = Math.Abs(quantity);
                break;
            default:
                throw new DomainException("Unknown movement kind.");
        }
        if (quantity > 100_000_000) throw new DomainException("The quantity is unrealistically large.");
        var movement = new StockMovement(position.WorkspaceId, position.WarehouseId, position.ProductId, kind, quantity, delta, position.OnHand + delta,
            occurredAt, recordedAt, reference, note, tenant.UserId, tenant.ActorName, sourceType, sourceId);
        position.Apply(delta);
        db.StockMovements.Add(movement);
        return movement;
    }

    /// <summary>Past sales imported to seed the demand rate: recorded in the ledger as sales that do not change stock.</summary>
    public StockMovement PostSalesHistory(InventoryBalance position, int quantity, DateTimeOffset occurredAt, DateTimeOffset recordedAt, string? reference)
    {
        if (quantity <= 0) throw new DomainException("The quantity sold must be positive.");
        if (quantity > 100_000_000) throw new DomainException("The quantity is unrealistically large.");
        var movement = new StockMovement(position.WorkspaceId, position.WarehouseId, position.ProductId, StockMovementKind.Sale, quantity, 0,
            position.OnHand, occurredAt, recordedAt, reference, "Sales history (demand only)", tenant.UserId, tenant.ActorName, "SalesHistory");
        db.StockMovements.Add(movement);
        return movement;
    }

    /// <summary>
    /// Sets each position's demand rate from recorded sales: units sold in the trailing <see cref="DemandWindowDays"/> days,
    /// divided by the days in the window, or by the days since the position's first movement when it is younger than that.
    /// Call after saving so the latest sales are included.
    /// </summary>
    public static async Task RefreshDemandAsync(IAppDbContext db, IReadOnlyCollection<InventoryBalance> balances, DateTimeOffset now, CancellationToken ct)
    {
        if (balances.Count == 0) return;
        var since = now.AddDays(-DemandWindowDays);
        var sold = (await db.StockMovements.AsNoTracking()
                .Where(m => m.Kind == StockMovementKind.Sale && m.OccurredAt > since && m.OccurredAt <= now)
                .GroupBy(m => new { m.WarehouseId, m.ProductId })
                .Select(g => new { g.Key.WarehouseId, g.Key.ProductId, Units = g.Sum(m => m.Quantity) }).ToListAsync(ct))
            .ToDictionary(x => (x.WarehouseId, x.ProductId), x => x.Units);
        var first = (await db.StockMovements.AsNoTracking()
                .GroupBy(m => new { m.WarehouseId, m.ProductId })
                .Select(g => new { g.Key.WarehouseId, g.Key.ProductId, First = g.Min(m => m.OccurredAt) }).ToListAsync(ct))
            .ToDictionary(x => (x.WarehouseId, x.ProductId), x => x.First);
        foreach (var b in balances)
        {
            var key = (b.WarehouseId, b.ProductId);
            var units = sold.GetValueOrDefault(key);
            var days = first.TryGetValue(key, out var f) ? Math.Clamp(Math.Ceiling((now - f).TotalDays), 1, DemandWindowDays) : DemandWindowDays;
            var rate = (decimal)units / (decimal)days;
            if (b.AverageDailyDemand != Math.Round(rate, 3)) b.SetDemandRate(rate);
        }
    }

    /// <summary>The positions this ledger touched (loaded or created).</summary>
    public IReadOnlyCollection<InventoryBalance> Touched => positions.Values;
}
