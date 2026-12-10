using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Operations;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Procurement;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Operations;

/// <summary>Suppliers and their scorecards, RFQs with simulated quotes, awards into purchase orders, and the PO register.</summary>
public sealed class ProcurementService(IAppDbContext db, ITenantContext tenant, SimulationLocks locks, SimulationBaselines baselines,
    ISimulationNotifier notifier, IAuditLog audit, WorkspaceClock clock, Inventory.StockLedger ledger)
{
    private sealed record SupplierRecord(int Orders, int Delivered, int OnTime, double? AvgDelay, int Open, decimal Spend, DateTimeOffset? Last)
    {
        public decimal Rate => SourcingModel.OnTimeRate(OnTime, Delivered);
    }

    private async Task<Dictionary<Guid, SupplierRecord>> RecordsAsync(CancellationToken ct)
    {
        var rows = await db.SupplierOrders.AsNoTracking().Where(o => o.SupplierId != null)
            .Select(o => new { SupplierId = o.SupplierId!.Value, o.Status, o.ReceivedAt, o.PromisedArrival, o.TotalCost }).ToListAsync(ct);
        return rows.GroupBy(r => r.SupplierId).ToDictionary(g => g.Key, g =>
        {
            var received = g.Where(r => r.ReceivedAt is not null).ToList();
            var late = received.Where(r => r.ReceivedAt > r.PromisedArrival).Select(r => (r.ReceivedAt!.Value - r.PromisedArrival).TotalHours).ToList();
            return new SupplierRecord(g.Count(), received.Count, received.Count - late.Count, late.Count == 0 ? null : Math.Round(late.Average(), 1),
                g.Count(r => r.Status == SupplierOrderStatus.Open), g.Sum(r => r.TotalCost), received.Max(r => r.ReceivedAt));
        });
    }

    public async Task<IReadOnlyList<SupplierScorecardDto>> SuppliersAsync(CancellationToken ct)
    {
        var suppliers = await db.Suppliers.AsNoTracking().OrderBy(s => s.Code).ToListAsync(ct);
        var hub = await db.Warehouses.AsNoTracking().FirstOrDefaultAsync(w => w.Kind == WarehouseKind.Hub, ct);
        var records = await RecordsAsync(ct);
        return suppliers.Select(s =>
        {
            var r = records.GetValueOrDefault(s.Id) ?? new SupplierRecord(0, 0, 0, null, 0, 0, null);
            return new SupplierScorecardDto(s.Id, s.Code, s.Name, s.City, s.Categories.Select(c => c.ToString()).ToList(), s.LeadTimeDays, s.PriceIndex,
                hub is null ? 0 : SourcingModel.DistanceKm(s.Latitude ?? hub.Latitude, s.Longitude ?? hub.Longitude, hub.Latitude, hub.Longitude),
                r.Orders, r.Delivered, r.OnTime, r.Rate, r.AvgDelay, r.Open, Math.Round(r.Spend, 0), r.Last);
        }).ToList();
    }

    // ── RFQs ──────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<RfqDetailDto> CreateRfqAsync(CreateRfqRequest request, CancellationToken ct)
    {
        var user = tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");
        if (double.IsNaN(request.NeededInDays) || request.NeededInDays <= 0) throw new DomainException("The need-by date must be in the future.");
        if ((await clock.GetAsync(ct)).IsLive)
            throw new DomainException("RFQs collect simulated supplier quotes, so they are only available in the demo workspace. Place a purchase order with the price your supplier quoted instead.");
        var now = await NowAsync(ct);
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProductId, ct) ?? throw new DomainException("Unknown product.");
        var site = await db.Warehouses.AsNoTracking().FirstOrDefaultAsync(w => w.Id == request.WarehouseId, ct) ?? throw new DomainException("Unknown site.");
        var suppliers = (await db.Suppliers.AsNoTracking().ToListAsync(ct)).Where(s => s.Supplies(product.Category)).OrderBy(s => s.Code).ToList();
        if (suppliers.Count == 0) throw new DomainException($"No supplier in this workspace supplies {product.Category}.");

        var count = await db.Rfqs.CountAsync(ct);
        var rfq = new Rfq(tenant.RequireWorkspace(), $"RFQ-{count + 1:0000}", product.Id, site.Id, request.Units, now,
            now.AddHours(Math.Round(request.NeededInDays * 24)), request.Note, user, tenant.ActorName);

        // Every supplier of the category responds. Quote figures are deterministic for (RFQ, supplier).
        var records = await RecordsAsync(ct);
        var drafts = suppliers.Select(s =>
        {
            var km = SourcingModel.DistanceKm(s.Latitude ?? site.Latitude, s.Longitude ?? site.Longitude, site.Latitude, site.Longitude);
            var unit = SourcingModel.UnitPrice(product.UnitCost, s.PriceIndex, SourcingModel.Draw(rfq.Id, s.Id, 1), rfq.Units);
            var freight = SourcingModel.Freight(rfq.Units * product.UnitVolumeM3, km);
            var lead = SourcingModel.LeadTimeHours(s.LeadTimeDays, SourcingModel.TransitHours(km), SourcingModel.Draw(rfq.Id, s.Id, 2));
            var landed = Math.Round(unit * rfq.Units + freight, 2);
            var rate = records.GetValueOrDefault(s.Id)?.Rate ?? SourcingModel.OnTimeRate(0, 0);
            return (Supplier: s, Unit: unit, Freight: freight, Lead: lead, Risk: SourcingModel.RiskAdjusted(landed, rate), OnTime: now.AddHours(lead) <= rfq.NeededBy);
        }).ToList();
        var pool = drafts.Any(d => d.OnTime) ? drafts.Where(d => d.OnTime) : drafts;
        var best = pool.OrderBy(d => d.Risk).ThenBy(d => d.Lead).First().Supplier.Id;
        foreach (var d in drafts) rfq.AddQuote(d.Supplier.Id, d.Unit, d.Freight, d.Lead, d.Supplier.Id == best, d.Risk);

        db.Rfqs.Add(rfq);
        audit.Record("rfq.issue", "Rfq", rfq.Id.ToString(), AuditOutcome.Success,
            after: new { rfq.Number, product.Sku, site = site.Code, rfq.Units, rfq.NeededBy, quotes = drafts.Count });
        await db.SaveChangesAsync(ct);
        return await GetRfqAsync(rfq.Id, ct);
    }

    public async Task<IReadOnlyList<RfqSummaryDto>> RfqsAsync(string? status, CancellationToken ct)
    {
        var q = db.Rfqs.AsNoTracking();
        if (Enum.TryParse<RfqStatus>(status, true, out var st)) q = q.Where(r => r.Status == st);
        var rfqs = await q.OrderByDescending(r => r.CreatedAt).Take(100).ToListAsync(ct);
        var lookups = await LookupsAsync(ct);
        return rfqs.Select(r => Summary(r, lookups)).ToList();
    }

    public async Task<RfqDetailDto> GetRfqAsync(Guid id, CancellationToken ct)
    {
        var rfq = await db.Rfqs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("RFQ not found.");
        var now = await NowAsync(ct);
        var lookups = await LookupsAsync(ct);
        var records = await RecordsAsync(ct);
        var product = lookups.Products[rfq.ProductId];
        var quotes = rfq.Quotes.Select(q =>
        {
            var s = lookups.Suppliers[q.SupplierId];
            var goods = Math.Round(q.UnitPrice * rfq.Units, 2);
            var landed = goods + q.Freight;
            // An open RFQ is judged from now (when an award would place the order); an awarded one from its award.
            var from = rfq.AwardedAt ?? now;
            return new QuoteDto(q.Id, s.Id, s.Code, s.Name, s.City, q.UnitPrice, goods, q.Freight, landed, Math.Round(landed / rfq.Units, 2), q.LeadTimeHours,
                from.AddHours(q.LeadTimeHours), from.AddHours(q.LeadTimeHours) <= rfq.NeededBy, records.GetValueOrDefault(s.Id)?.Rate ?? SourcingModel.OnTimeRate(0, 0),
                q.RiskAdjustedCost, q.Recommended, q.Id == rfq.AwardedQuoteId);
        }).OrderBy(q => q.RiskAdjustedCost).ToList();

        var rec = quotes.FirstOrDefault(q => q.Recommended);
        var recommendation = rec is null ? "No quotes."
            : !rec.MeetsNeedBy && rfq.Status == RfqStatus.Open
                ? $"No supplier can deliver by the need-by date any more. {rec.SupplierName} has the lowest risk-adjusted cost, promising {rec.PromisedBy:dd MMM}."
                : $"{rec.SupplierName}: lowest landed cost once its {rec.OnTimeRate * 100:0}% on-time record is priced in, among suppliers that can meet the date.";

        var canManage = tenant.HasPermission(Permissions.ProcurementManage);
        string? blocked = rfq.Status != RfqStatus.Open ? $"{rfq.Number} is {rfq.Status.ToString().ToLowerInvariant()}."
            : !canManage ? "Your role does not include procurement.manage."
            : null;
        return new RfqDetailDto(Summary(rfq, lookups), rfq.Note, product.UnitCost, now, quotes, recommendation, rfq.AwardedByName, rfq.AwardedAt,
            new RfqPermissionsDto(blocked is null, blocked, canManage && rfq.Status == RfqStatus.Open, tenant.ApprovalLimit));
    }

    /// <summary>
    /// Awards a quote: places the purchase order now, under the simulation lock. The award must fit the awarder's approval limit.
    /// When the goods really arrive follows the supplier's reliability; the PO shows only the promised date until then.
    /// </summary>
    public async Task<RfqDetailDto> AwardAsync(Guid id, AwardRequest request, CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        using (await locks.AcquireAsync(wsId, ct))
        {
            var rfq = await db.Rfqs.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("RFQ not found.");
            var quote = rfq.Quotes.FirstOrDefault(q => q.Id == request.QuoteId) ?? throw new DomainException("That quote does not belong to this RFQ.");
            var total = Math.Round(quote.UnitPrice * rfq.Units, 2) + quote.Freight;
            if (total > tenant.ApprovalLimit)
            {
                var reason = $"This award commits {total:N0}, above your approval limit of {tenant.ApprovalLimit:N0}. Ask a role with a higher limit to award it.";
                await audit.RecordNowAsync("rfq.award", "Rfq", id.ToString(), AuditOutcome.Denied, reason, ct);
                throw new ForbiddenException(reason);
            }
            var ws = await db.Workspaces.SingleAsync(w => w.Id == wsId, ct);
            var now = ws.SimulationTime;
            var supplier = await db.Suppliers.AsNoTracking().FirstAsync(s => s.Id == quote.SupplierId, ct);
            var promised = now.AddHours(quote.LeadTimeHours);
            var arrival = promised + SourcingModel.Slip(supplier.Reliability, SourcingModel.Draw(rfq.Id, supplier.Id, 3), SourcingModel.Draw(rfq.Id, supplier.Id, 4));

            var numbers = (await db.SupplierOrders.Select(o => o.Number).ToListAsync(ct)).ToHashSet();
            var serial = numbers.Count(n => !n.Contains("-H"));
            string number;
            do number = $"PO-{now:yy}-{++serial:0000}"; while (!numbers.Add(number));
            var po = SupplierOrder.FromQuote(ws.Id, number, rfq.WarehouseId, rfq.ProductId, rfq.Units, supplier.Id, rfq.Id, quote.UnitPrice, quote.Freight,
                now, promised, arrival);
            rfq.Award(quote.Id, po.Id, tenant.ActorName, now);
            db.SupplierOrders.Add(po);
            audit.Record("rfq.award", "Rfq", rfq.Id.ToString(), AuditOutcome.Success,
                after: new { rfq.Number, po = po.Number, supplier = supplier.Code, total, promised, recommended = quote.Recommended });
            await db.SaveChangesAsync(ct);

            var baseline = await baselines.FindAsync(ws.Id, ct);
            await notifier.PublishAsync(ws.Id, new SimulationTickDto(SimulationService.ToState(ws, baseline?.SimulationTime), []), ct);
        }
        return await GetRfqAsync(id, ct);
    }

    public async Task<RfqDetailDto> CancelRfqAsync(Guid id, CancellationToken ct)
    {
        var rfq = await db.Rfqs.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("RFQ not found.");
        rfq.Cancel();
        audit.Record("rfq.cancel", "Rfq", rfq.Id.ToString(), AuditOutcome.Success, after: new { rfq.Number });
        await db.SaveChangesAsync(ct);
        return await GetRfqAsync(id, ct);
    }

    // ── Live purchase orders ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Places a purchase order in a live workspace at the price the supplier quoted. It must fit the buyer's approval limit.</summary>
    public async Task<PurchaseOrderDto> PlaceOrderAsync(PlaceOrderRequest request, CancellationToken ct)
    {
        var time = await clock.RequireLiveAsync(ct);
        var wsId = tenant.RequireWorkspace();
        if (request.Units <= 0) throw new DomainException("Order a positive quantity.");
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProductId, ct) ?? throw new DomainException("Unknown product.");
        var site = await db.Warehouses.AsNoTracking().FirstOrDefaultAsync(w => w.Id == request.WarehouseId, ct) ?? throw new DomainException("Unknown site.");
        Supplier? supplier = null;
        if (request.SupplierId is { } sid)
            supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid, ct) ?? throw new DomainException("Unknown supplier.");

        var total = Math.Round(request.UnitPrice * request.Units, 2) + request.Freight;
        if (total > tenant.ApprovalLimit)
        {
            var reason = $"This order commits {total:N0}, above your approval limit of {tenant.ApprovalLimit:N0}. Ask a role with a higher limit to place it.";
            await audit.RecordNowAsync("po.place", "SupplierOrder", null, AuditOutcome.Denied, reason, ct);
            throw new ForbiddenException(reason);
        }

        SupplierOrder po;
        using (await locks.AcquireAsync(wsId, ct))
        {
            var numbers = (await db.SupplierOrders.Select(o => o.Number).ToListAsync(ct)).ToHashSet();
            var serial = numbers.Count(n => !n.Contains("-H"));
            string number;
            do number = $"PO-{time.Now.ToOffset(Domain.Simulation.DemandModel.Ist):yy}-{++serial:0000}"; while (!numbers.Add(number));
            po = SupplierOrder.Place(wsId, number, site.Id, product.Id, request.Units, supplier?.Id, request.UnitPrice, request.Freight, time.Now,
                request.PromisedArrival.ToUniversalTime());
            db.SupplierOrders.Add(po);
            audit.Record("po.place", "SupplierOrder", po.Id.ToString(), AuditOutcome.Success,
                after: new { po.Number, supplier = supplier?.Code, site = site.Code, product.Sku, po.Units, request.UnitPrice, request.Freight, total, po.PromisedArrival });
            await db.SaveChangesAsync(ct);
        }
        return await OrderAsync(po.Id, ct);
    }

    /// <summary>Records delivery of an open purchase order: its units are received into the site's stock through the ledger.</summary>
    public async Task<PurchaseOrderDto> ReceiveOrderAsync(Guid id, ReceiveOrderRequest request, CancellationToken ct)
    {
        var time = await clock.RequireLiveAsync(ct);
        using (await locks.AcquireAsync(tenant.RequireWorkspace(), ct))
        {
            var po = await db.SupplierOrders.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Purchase order not found.");
            var at = Inventory.StockLedger.CheckDate(request.ReceivedAt, time.Now);
            if (at < po.OrderedAt) throw new DomainException("An order cannot be received before it was placed.");
            po.MarkReceived(at);
            var position = await ledger.PositionAsync(po.WarehouseId, po.ProductId, ct);
            ledger.Post(position, StockMovementKind.Receipt, po.Units, at, time.Now, po.Number, request.Note, "PurchaseOrder", po.Id);
            audit.Record("po.receive", "SupplierOrder", po.Id.ToString(), AuditOutcome.Success,
                after: new { po.Number, po.Units, receivedAt = at, late = at > po.PromisedArrival, onHand = position.OnHand });
            await db.SaveChangesAsync(ct);
        }
        return await OrderAsync(id, ct);
    }

    public async Task<PurchaseOrderDto> CancelOrderAsync(Guid id, CancellationToken ct)
    {
        var time = await clock.RequireLiveAsync(ct);
        var po = await db.SupplierOrders.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Purchase order not found.");
        po.Cancel(time.Now);
        audit.Record("po.cancel", "SupplierOrder", po.Id.ToString(), AuditOutcome.Success, after: new { po.Number });
        await db.SaveChangesAsync(ct);
        return await OrderAsync(id, ct);
    }

    private async Task<PurchaseOrderDto> OrderAsync(Guid id, CancellationToken ct)
    {
        var o = await db.SupplierOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Purchase order not found.");
        var time = await clock.GetAsync(ct);
        var l = await LookupsAsync(ct);
        return ToDto(o, time.Now, l.Products, l.Suppliers, l.Warehouses, new Dictionary<Guid, string>(),
            time.IsLive && tenant.HasPermission(Permissions.InventoryRecord), time.IsLive && tenant.HasPermission(Permissions.ProcurementManage));
    }

    // ── Purchase orders ───────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<PurchaseOrderDto>> PurchaseOrdersAsync(string? status, CancellationToken ct)
    {
        var orders = await db.SupplierOrders.AsNoTracking().OrderByDescending(o => o.OrderedAt).Take(300).ToListAsync(ct);
        var time = await clock.GetAsync(ct);
        var now = time.Now;
        var canManage = time.IsLive && tenant.HasPermission(Permissions.ProcurementManage);
        var canReceive = time.IsLive && tenant.HasPermission(Permissions.InventoryRecord);
        var lookups = await LookupsAsync(ct);
        var rfqNumbers = await db.Rfqs.AsNoTracking().Select(r => new { r.Id, r.Number }).ToDictionaryAsync(r => r.Id, r => r.Number, ct);
        var all = orders.Select(o => ToDto(o, now, lookups.Products, lookups.Suppliers, lookups.Warehouses, rfqNumbers, canReceive, canManage)).ToList();
        return status?.ToLowerInvariant() switch
        {
            "open" => all.Where(o => o.Status is "Open" or "Overdue").ToList(),
            "received" => all.Where(o => o.Status is "Received" or "ReceivedLate").ToList(),
            "cancelled" => all.Where(o => o.Status == "Cancelled").ToList(),
            _ => all,
        };
    }

    internal static PurchaseOrderDto ToDto(SupplierOrder o, DateTimeOffset now, IReadOnlyDictionary<Guid, Product> products,
        IReadOnlyDictionary<Guid, Supplier> suppliers, IReadOnlyDictionary<Guid, Warehouse> warehouses, IReadOnlyDictionary<Guid, string> rfqNumbers,
        bool canReceive = false, bool canCancel = false)
    {
        var p = products.GetValueOrDefault(o.ProductId);
        var s = o.SupplierId is { } sid ? suppliers.GetValueOrDefault(sid) : null;
        var landed = o.Units == 0 ? 0 : Math.Round(o.TotalCost / o.Units, 2);
        var standard = p?.UnitCost ?? 0;
        var status = o.Status == SupplierOrderStatus.Cancelled ? "Cancelled"
            : o.Status == SupplierOrderStatus.Received
            ? (o.ReceivedAt > o.PromisedArrival ? "ReceivedLate" : "Received")
            : now > o.PromisedArrival ? "Overdue" : "Open";
        double? delay = o.Status == SupplierOrderStatus.Received && o.ReceivedAt > o.PromisedArrival
            ? Math.Round((o.ReceivedAt!.Value - o.PromisedArrival).TotalHours, 1)
            : status == "Overdue" ? Math.Round((now - o.PromisedArrival).TotalHours, 1) : null;
        var source = o.ProposalId is not null ? "Proposal" : o.RfqId is not null ? "RFQ" : o.Number.Contains("-H") ? "History" : "Manual";
        return new PurchaseOrderDto(o.Id, o.Number, source, s?.Code, s?.Name ?? (o.ProposalId is not null ? "Spot market" : null), o.ProductId, p?.Sku ?? "?",
            p?.Name ?? "?", warehouses.GetValueOrDefault(o.WarehouseId)?.Code ?? "?", o.Units, o.UnitPrice, o.GoodsCost, o.FreightCost, o.TotalCost, landed,
            standard, standard == 0 ? 0 : Math.Round((landed - standard) / standard, 4), o.OrderedAt, o.PromisedArrival, status, o.ReceivedAt, delay,
            o.RfqId is { } rid ? rfqNumbers.GetValueOrDefault(rid) : null, o.CancelledAt,
            canReceive && o.Status == SupplierOrderStatus.Open, canCancel && o.Status == SupplierOrderStatus.Open);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────

    internal sealed record Lookups(Dictionary<Guid, Product> Products, Dictionary<Guid, Supplier> Suppliers, Dictionary<Guid, Warehouse> Warehouses,
        Dictionary<Guid, string> RfqOrders);

    internal async Task<Lookups> LookupsAsync(CancellationToken ct) => new(
        await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct),
        await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, ct),
        await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, ct),
        await db.SupplierOrders.AsNoTracking().Where(o => o.RfqId != null).ToDictionaryAsync(o => o.Id, o => o.Number, ct));

    private async Task<DateTimeOffset> NowAsync(CancellationToken ct) => (await clock.GetAsync(ct)).Now;

    private static RfqSummaryDto Summary(Rfq r, Lookups l)
    {
        var p = l.Products[r.ProductId];
        var awarded = r.AwardedQuoteId is { } qid ? r.Quotes.FirstOrDefault(q => q.Id == qid) : null;
        return new RfqSummaryDto(r.Id, r.Number, r.Status.ToString(), p.Id, p.Sku, p.Name, p.Category.ToString(), r.WarehouseId,
            l.Warehouses.GetValueOrDefault(r.WarehouseId)?.Code ?? "?", r.Units, r.IssuedAt, r.NeededBy, r.Quotes.Count,
            r.Quotes.Count == 0 ? null : r.Quotes.Min(q => Math.Round(q.UnitPrice * r.Units, 2) + q.Freight),
            awarded is null ? null : l.Suppliers.GetValueOrDefault(awarded.SupplierId)?.Name,
            r.PurchaseOrderId is { } po ? l.RfqOrders.GetValueOrDefault(po) : null, r.CreatedByName, r.CreatedAt);
    }
}
