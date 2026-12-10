using System.Linq.Expressions;
using Metaspatial.Application.Abstractions;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Inventory;

public sealed class InventoryQueries(IAppDbContext db)
{
    /// <summary>Flat, EF-composable projection (init properties so later Where/OrderBy translate to SQL).</summary>
    public sealed class Row
    {
        public Guid BalanceId { get; init; }
        public Guid WarehouseId { get; init; }
        public string WarehouseCode { get; init; } = "";
        public string City { get; init; } = "";
        public Guid ProductId { get; init; }
        public string Sku { get; init; } = "";
        public string ProductName { get; init; } = "";
        public string Category { get; init; } = "";
        public int OnHand { get; init; }
        public int Reserved { get; init; }
        public int SafetyStock { get; init; }
        public int ReorderPoint { get; init; }
        public decimal AverageDailyDemand { get; init; }
        public decimal UnitCost { get; init; }
        public decimal? DaysOfCover { get; init; }
    }

    internal IQueryable<Row> QueryRows(Expression<Func<InventoryBalance, bool>>? filter = null)
    {
        var q = db.InventoryBalances.AsNoTracking();
        if (filter is not null) q = q.Where(filter);
        return q.Join(db.Warehouses, b => b.WarehouseId, w => w.Id, (b, w) => new Row
        {
            BalanceId = b.Id, WarehouseId = b.WarehouseId, WarehouseCode = w.Code, City = w.City, ProductId = b.ProductId,
            Sku = b.Product!.Sku, ProductName = b.Product.Name, Category = b.Product.Category,
            OnHand = b.OnHand, Reserved = b.Reserved, SafetyStock = b.SafetyStock, ReorderPoint = b.ReorderPoint,
            AverageDailyDemand = b.AverageDailyDemand, UnitCost = b.Product.UnitCost,
            DaysOfCover = b.AverageDailyDemand > 0 ? (b.OnHand - b.Reserved) / b.AverageDailyDemand : null,
        });
    }

    public async Task<PagedResult<InventoryRowDto>> ListAsync(InventoryQuery query, CancellationToken ct)
    {
        Expression<Func<InventoryBalance, bool>>? filter = query.Status?.ToLowerInvariant() switch
        {
            "stockout" => b => b.OnHand - b.Reserved <= 0,
            "critical" => b => b.OnHand - b.Reserved > 0 && b.OnHand - b.Reserved < b.SafetyStock,
            "low" => b => b.OnHand - b.Reserved >= b.SafetyStock && b.OnHand - b.Reserved <= b.ReorderPoint,
            "healthy" => b => b.OnHand - b.Reserved > b.ReorderPoint,
            "atrisk" => b => b.OnHand - b.Reserved <= b.ReorderPoint,
            _ => null,
        };
        var rows = QueryRows(filter);
        if (query.WarehouseId is { } wid) rows = rows.Where(r => r.WarehouseId == wid);
        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            var cat = query.Category.Trim();
            rows = rows.Where(r => r.Category == cat);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            rows = rows.Where(r => r.Sku.ToLower().Contains(term) || r.ProductName.ToLower().Contains(term));
        }

        rows = query.Sort switch
        {
            "sku" => rows.OrderBy(r => r.Sku).ThenBy(r => r.WarehouseCode),
            "-value" => rows.OrderByDescending(r => r.OnHand * r.UnitCost),
            "value" => rows.OrderBy(r => r.OnHand * r.UnitCost),
            "-onHand" => rows.OrderByDescending(r => r.OnHand),
            "onHand" => rows.OrderBy(r => r.OnHand),
            "-cover" => rows.OrderByDescending(r => r.DaysOfCover),
            _ => rows.OrderBy(r => r.DaysOfCover == null).ThenBy(r => r.DaysOfCover).ThenBy(r => r.Sku),
        };

        var page = new Contracts.PageQuery(query.Page, query.PageSize);
        var total = await rows.CountAsync(ct);
        var items = await rows.Skip((page.SafePage - 1) * page.SafePageSize).Take(page.SafePageSize).ToListAsync(ct);
        return new PagedResult<InventoryRowDto>(items.Select(ToDto).ToList(), page.SafePage, page.SafePageSize, total);
    }

    public static InventoryRowDto ToDto(Row r)
    {
        var available = Math.Max(0, r.OnHand - r.Reserved);
        return new InventoryRowDto(r.BalanceId, r.WarehouseId, r.WarehouseCode, r.City, r.ProductId, r.Sku, r.ProductName, r.Category.ToString(),
            r.OnHand, r.Reserved, available, r.SafetyStock, r.ReorderPoint, r.AverageDailyDemand,
            r.DaysOfCover is { } d ? Math.Round(Math.Max(0, d), 1) : null,
            InventoryBalance.Classify(available, r.SafetyStock, r.ReorderPoint).ToString(), r.UnitCost, r.OnHand * r.UnitCost);
    }
}
