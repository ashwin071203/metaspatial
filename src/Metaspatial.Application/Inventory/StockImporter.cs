using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.MasterData;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using static Metaspatial.Application.MasterData.ImportRunner;

namespace Metaspatial.Application.Inventory;

/// <summary>
/// CSV import of recorded operations into the stock ledger: opening stock, past sales (demand history only), sales and
/// receipts. Rows are applied in file order and every row is a new ledger entry; nothing is saved unless every row is valid.
/// </summary>
public sealed class StockImporter(IAppDbContext db, ITenantContext tenant, WorkspaceClock clock, StockLedger ledger, SimulationLocks locks, IAuditLog audit)
{
    public static readonly IReadOnlyList<ImportDefinition> Definitions =
    [
        new("opening-stock", "Opening stock", "What each site holds when you start: sets on-hand to the quantity given.", "site_code + sku (sets the quantity)",
        [
            Col("site_code", true, "Code of an existing site.", "CBE-DC"),
            Col("sku", true, "SKU of an existing product.", "TV-55-OLED"),
            Col("quantity", true, "Units on hand.", "120"),
            Col("as_of", false, "Date of the count (default now). yyyy-mm-dd, India time unless a zone is given.", "2026-12-01"),
            Col("reference", false, "Optional reference, e.g. a stock-take sheet.", "ST-2026-12"),
        ]),
        new("sales-history", "Sales history", "Past sales, to give each position a demand rate from day one. Does not change stock.", "each row is a new entry",
        [
            Col("site_code", true, "Code of an existing site.", "CBE-DC"),
            Col("sku", true, "SKU of an existing product.", "TV-55-OLED"),
            Col("date", true, "Date of the sale (or the day the total covers).", "2026-11-20"),
            Col("quantity", true, "Units sold.", "6"),
            Col("reference", false, "Optional invoice or report reference.", "DSR-1120"),
        ]),
        new("sales", "Sales", "Sales to customers: reduces stock and counts toward demand.", "each row is a new entry",
        [
            Col("site_code", true, "Code of an existing site.", "CBE-DC"),
            Col("sku", true, "SKU of an existing product.", "TV-55-OLED"),
            Col("quantity", true, "Units sold.", "4"),
            Col("date", false, "Date of the sale (default now).", "2026-12-08"),
            Col("reference", false, "Invoice or order number.", "INV-55012"),
        ]),
        new("receipts", "Receipts", "Goods received that are not on a purchase order in this system: increases stock.", "each row is a new entry",
        [
            Col("site_code", true, "Code of an existing site.", "CBE-DC"),
            Col("sku", true, "SKU of an existing product.", "TV-55-OLED"),
            Col("quantity", true, "Units received.", "40"),
            Col("date", false, "Date received (default now).", "2026-12-08"),
            Col("reference", false, "Delivery note or GRN number.", "GRN-8841"),
            Col("note", false, "Optional note.", "Supplier direct delivery"),
        ]),
    ];

    public static ImportDefinition? Find(string kind) => Definitions.FirstOrDefault(d => d.Kind == kind);

    public async Task<ImportResultDto> ImportAsync(string kind, string? text, bool dryRun, CancellationToken ct)
    {
        var def = Find(kind) ?? throw new NotFoundException($"Unknown import “{kind}”.");
        var time = await clock.RequireLiveAsync(ct);
        var now = time.Now;
        var sites = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Code, StringComparer.OrdinalIgnoreCase, ct);
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Sku, StringComparer.OrdinalIgnoreCase, ct);
        var openingSeen = new HashSet<(Guid, Guid)>();
        var units = 0L;

        using var _ = await locks.AcquireAsync(tenant.RequireWorkspace(), ct);
        await ledger.PreloadAsync(ct);

        async Task<bool> Apply(ImportRow r)
        {
            var site = sites.GetValueOrDefault(r.Req("site_code")) ?? throw new DomainException($"No site with code {r.Req("site_code")}.");
            var product = products.GetValueOrDefault(r.Req("sku")) ?? throw new DomainException($"No product with SKU {r.Req("sku")}.");
            var position = await ledger.PositionAsync(site.Id, product.Id, ct);
            var quantity = r.Int("quantity");
            switch (kind)
            {
                case "opening-stock":
                    if (!openingSeen.Add((site.Id, product.Id))) throw new DomainException($"{product.Sku} at {site.Code} appears more than once.");
                    ledger.Post(position, StockMovementKind.Opening, quantity, When(r, "as_of"), now, r.Opt("reference"), null, "Import");
                    break;
                case "sales-history":
                    ledger.PostSalesHistory(position, quantity, StockLedger.CheckDate(r.Date("date"), now), now, r.Opt("reference"));
                    break;
                case "sales":
                    ledger.Post(position, StockMovementKind.Sale, quantity, When(r, "date"), now, r.Opt("reference"), null, "Import");
                    break;
                case "receipts":
                    ledger.Post(position, StockMovementKind.Receipt, quantity, When(r, "date"), now, r.Opt("reference"), r.Opt("note"), "Import");
                    break;
            }
            units += quantity;
            return true;
        }

        DateTimeOffset When(ImportRow r, string column) => StockLedger.CheckDate(r.Opt(column) is null ? null : r.Date(column), now);

        return await RunAsync(def, text, dryRun, Apply, async () =>
        {
            audit.Record("stock.import", def.Label, null, AuditOutcome.Success, after: new { kind, units });
            await db.SaveChangesAsync(ct);
            await StockLedger.RefreshDemandAsync(db, ledger.Touched, now, ct);
            await db.SaveChangesAsync(ct);
        });
    }
}
