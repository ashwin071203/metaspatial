using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Inventory;

/// <summary>Recording receipts, sales, adjustments and counts by hand, and reading the stock ledger.</summary>
public sealed class StockLedgerService(IAppDbContext db, ITenantContext tenant, WorkspaceClock clock, StockLedger ledger, SimulationLocks locks,
    IAuditLog audit, InventoryQueries inventory)
{
    /// <summary>The kinds a person records directly; transfers come from shipments and opening stock from an import.</summary>
    public static readonly StockMovementKind[] ManualKinds =
        [StockMovementKind.Receipt, StockMovementKind.Sale, StockMovementKind.Adjustment, StockMovementKind.Count];

    public async Task<RecordedMovementDto> RecordAsync(RecordMovementRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<StockMovementKind>(request.Kind, true, out var kind) || !ManualKinds.Contains(kind))
            throw new DomainException("Choose Receipt, Sale, Adjustment or Count.");
        var time = await clock.RequireLiveAsync(ct);
        var occurredAt = StockLedger.CheckDate(request.OccurredAt, time.Now);
        var site = await db.Warehouses.AsNoTracking().FirstOrDefaultAsync(w => w.Id == request.WarehouseId, ct) ?? throw new DomainException("Unknown site.");
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProductId, ct) ?? throw new DomainException("Unknown product.");

        StockMovement movement;
        using (await locks.AcquireAsync(tenant.RequireWorkspace(), ct))
        {
            var position = await ledger.PositionAsync(site.Id, product.Id, ct);
            var before = position.OnHand;
            movement = ledger.Post(position, kind, request.Quantity, occurredAt, time.Now, request.Reference, request.Note);
            audit.Record($"stock.{kind.ToString().ToLowerInvariant()}", "StockMovement", movement.Id.ToString(), AuditOutcome.Success,
                before: new { onHand = before },
                after: new { site = site.Code, product.Sku, movement.Quantity, movement.Delta, onHand = position.OnHand, movement.Reference, movement.Note });
            await db.SaveChangesAsync(ct);
            if (kind == StockMovementKind.Sale)
            {
                await StockLedger.RefreshDemandAsync(db, [position], time.Now, ct);
                await db.SaveChangesAsync(ct);
            }
        }
        var row = await inventory.QueryRows(b => b.WarehouseId == site.Id && b.ProductId == product.Id).SingleAsync(ct);
        return new RecordedMovementDto(ToDto(movement, site.Code, product.Sku, product.Name), InventoryQueries.ToDto(row));
    }

    public async Task<PagedResult<StockMovementDto>> ListAsync(Guid? warehouseId, Guid? productId, string? kind, int? page, int? pageSize, CancellationToken ct)
    {
        var q = db.StockMovements.AsNoTracking();
        if (warehouseId is { } w) q = q.Where(m => m.WarehouseId == w);
        if (productId is { } p) q = q.Where(m => m.ProductId == p);
        if (Enum.TryParse<StockMovementKind>(kind, true, out var k)) q = q.Where(m => m.Kind == k);
        var paging = new PageQuery(page ?? 1, pageSize ?? 50);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(m => m.RecordedAt).ThenByDescending(m => m.OccurredAt)
            .Skip((paging.SafePage - 1) * paging.SafePageSize).Take(paging.SafePageSize).ToListAsync(ct);
        var sites = await db.Warehouses.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(x => x.Id, x => new { x.Sku, x.Name }, ct);
        return new PagedResult<StockMovementDto>(items.Select(m =>
        {
            var pr = products.GetValueOrDefault(m.ProductId);
            return ToDto(m, sites.GetValueOrDefault(m.WarehouseId) ?? "?", pr?.Sku ?? "?", pr?.Name ?? "?");
        }).ToList(), paging.SafePage, paging.SafePageSize, total);
    }

    public static StockMovementDto ToDto(StockMovement m, string siteCode, string sku, string productName) =>
        new(m.Id, m.WarehouseId, siteCode, m.ProductId, sku, productName, m.Kind.ToString(), m.Quantity, m.Delta, m.BalanceAfter, m.OccurredAt,
            m.RecordedAt, m.Reference, m.Note, m.RecordedByName, m.SourceType, m.SourceId);
}
