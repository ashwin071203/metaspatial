using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Scenarios;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Scenarios;

public sealed class ScenarioService(IAppDbContext db, ITenantContext tenant, SimulationLocks locks, DisruptionService disruptions, IAuditLog audit,
    WorkspaceClock workspaceClock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ScenarioDetailDto> CreateAsync(CreateScenarioRequest request, CancellationToken ct)
    {
        var wsId = tenant.RequireWorkspace();
        var user = tenant.UserId ?? throw new ForbiddenException("A signed-in user is required.");
        if (request.HorizonDays is < 1 or > Scenario.MaxHorizonDays)
            throw new DomainException($"The horizon must be between 1 and {Scenario.MaxHorizonDays} days.");

        CheckpointPayload start;
        string startLabel;
        if (request.CheckpointId is { } cpId)
        {
            var cp = await db.SimulationCheckpoints.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cpId, ct)
                     ?? throw new NotFoundException("Checkpoint not found.");
            start = CheckpointPayload.Deserialize(cp.Payload);
            startLabel = $"Checkpoint · {cp.Name}";
        }
        else
        {
            // A consistent read of the live state: the clock cannot move while we copy it.
            using var _ = await locks.AcquireAsync(wsId, ct);
            var time = await workspaceClock.GetAsync(ct);
            start = await CheckpointPayload.CaptureAsync(db, time.Now, ct);
            startLabel = time.IsLive ? "Recorded state (forecast)" : "Live state";
        }

        var master = await EngineState.MasterData.LoadAsync(db, ct);
        var categories = await db.Categories.Select(c => c.Name).ToListAsync(ct);
        var resolved = DisruptionSpecs.Resolve(request.Disruptions, start.Time, master.Warehouses, master.Lanes, request.HorizonDays, categories);
        var windows = resolved.Select(r => r.ToWindow(Guid.CreateVersion7())).ToList();
        var stored = windows.Select(ToDto).ToList();

        var count = await db.Scenarios.CountAsync(ct);
        var scenario = new Scenario(wsId, $"SCN-{count + 1:0000}", request.Name, request.Description, request.CheckpointId, startLabel, start.Time,
            request.HorizonDays, JsonSerializer.Serialize(stored, Json), user, tenant.ActorName);

        var clock = Stopwatch.StartNew();
        try
        {
            var result = ScenarioRunner.Run(wsId, start, master, windows, request.HorizonDays);
            var lostMarginDelta = result.Variant.Kpis.LostMargin - result.Control.Kpis.LostMargin;
            scenario.Complete(JsonSerializer.Serialize(result, Json), result.Control.Kpis.LostUnits, result.Variant.Kpis.LostUnits, lostMarginDelta,
                (int)clock.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is DomainException or InvalidOperationException)
        {
            scenario.Fail(ex.Message, (int)clock.ElapsedMilliseconds);
        }

        db.Scenarios.Add(scenario);
        audit.Record("scenario.run", "Scenario", scenario.Id.ToString(), scenario.Status == ScenarioStatus.Completed ? AuditOutcome.Success : AuditOutcome.Failed,
            after: new { scenario.Number, scenario.Name, scenario.StartLabel, scenario.HorizonDays, disruptions = stored.Select(d => d.Label) },
            detail: scenario.Error);
        await db.SaveChangesAsync(ct);
        return await ToDetailAsync(scenario, ct);
    }

    public async Task<IReadOnlyList<ScenarioSummaryDto>> ListAsync(CancellationToken ct)
    {
        var rows = await db.Scenarios.AsNoTracking().OrderByDescending(s => s.CreatedAt).Take(100)
            .Select(s => new
            {
                s.Id, s.Number, s.Name, s.Description, s.Status, s.StartLabel, s.StartTime, s.HorizonDays, s.DisruptionsJson, s.LostUnitsControl,
                s.LostUnitsVariant, s.LostMarginDelta, s.CreatedByName, s.CreatedAt, s.RunMs,
            })
            .ToListAsync(ct);
        return rows.Select(s => new ScenarioSummaryDto(s.Id, s.Number, s.Name, s.Description, s.Status.ToString(), s.StartLabel, s.StartTime, s.HorizonDays,
            ReadDisruptions(s.DisruptionsJson).Count, s.LostUnitsControl, s.LostUnitsVariant, s.LostMarginDelta, s.CreatedByName, s.CreatedAt, s.RunMs)).ToList();
    }

    public async Task<ScenarioDetailDto> GetAsync(Guid id, CancellationToken ct) => await ToDetailAsync(await FindAsync(id, ct), ct);

    /// <summary>Applies the scenario's disruptions to the live simulation, at the same offsets from the current simulation time.</summary>
    public async Task<IReadOnlyList<LiveDisruptionDto>> InjectAsync(Guid id, CancellationToken ct)
    {
        var scenario = await FindAsync(id, ct);
        var specs = ReadDisruptions(scenario.DisruptionsJson).Select(d => new DisruptionSpecDto(d.Kind, d.LaneId, d.WarehouseId, d.Category, d.Percent,
            (d.StartsAt - scenario.StartTime).TotalHours, (d.EndsAt - d.StartsAt).TotalHours, d.Label)).ToList();
        return await disruptions.InjectAsync(new InjectDisruptionsRequest(specs, $"From {scenario.Number} · {scenario.Name}"), scenario.Id, ct);
    }

    public async Task<(string FileName, string Csv)> ReportCsvAsync(Guid id, CancellationToken ct)
    {
        var s = await FindAsync(id, ct);
        var r = Read(s) ?? throw new ConflictException($"{s.Number} has no results to export.");
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        void Row(params object?[] cells) => sb.AppendLine(string.Join(',', cells.Select(c => Csv(Convert.ToString(c, inv)))));

        Row("METASPATIAL scenario report — SIMULATED DATA");
        Row("Scenario", s.Number, s.Name);
        Row("Start", s.StartLabel, r.Start.ToString("O", inv));
        Row("Horizon (days)", s.HorizonDays);
        foreach (var d in ReadDisruptions(s.DisruptionsJson)) Row("Disruption", d.Label, d.StartsAt.ToString("O", inv), d.EndsAt.ToString("O", inv));
        sb.AppendLine();
        Row("KPI", "Control", "Variant", "Delta");
        void Kpi(string name, decimal c, decimal v) => Row(name, c, v, v - c);
        var (ck, vk) = (r.Control.Kpis, r.Variant.Kpis);
        Kpi("Demand (units)", ck.DemandUnits, vk.DemandUnits);
        Kpi("Served (units)", ck.ServedUnits, vk.ServedUnits);
        Kpi("Lost sales (units)", ck.LostUnits, vk.LostUnits);
        Kpi("Fill rate", ck.FillRate, vk.FillRate);
        Kpi("Lost revenue", ck.LostRevenue, vk.LostRevenue);
        Kpi("Lost margin", ck.LostMargin, vk.LostMargin);
        Kpi("Stockout events", ck.StockoutEvents, vk.StockoutEvents);
        Kpi("Shipments delivered", ck.ShipmentsDelivered, vk.ShipmentsDelivered);
        Kpi("Shipments delayed", ck.ShipmentsDelayed, vk.ShipmentsDelayed);
        Kpi("Linehauls held", ck.LinehaulsHeld, vk.LinehaulsHeld);
        Kpi("Supplier receipts missed", ck.ReceiptsMissed, vk.ReceiptsMissed);
        Kpi("End inventory value (incl. in transit)", ck.EndInventoryValue, vk.EndInventoryValue);
        sb.AppendLine();
        Row("Day", "World", "Site", "Utilization", "Available units", "Critical SKUs", "Stockouts", "Health", "Lost units (cumulative)");
        var codes = r.Sites.ToDictionary(x => x.Id, x => x.Code);
        foreach (var (world, result) in new[] { ("Control", r.Control), ("Variant", r.Variant) })
        foreach (var day in result.Days)
        foreach (var site in day.Sites)
            Row(day.Day, world, codes.GetValueOrDefault(site.WarehouseId, "?"), site.Utilization, site.Available, site.Critical, site.Stockouts, site.Health, site.LostUnits);

        return ($"{s.Number.ToLowerInvariant()}-report.csv", sb.ToString());
    }

    private static string Csv(string? value)
    {
        value ??= "";
        // Neutralise spreadsheet formulas and quote anything with separators.
        if (value.Length > 0 && "=+-@".Contains(value[0]) && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _)) value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    private async Task<Scenario> FindAsync(Guid id, CancellationToken ct) =>
        await db.Scenarios.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Scenario not found.");

    private static List<DisruptionDto> ReadDisruptions(string json) => JsonSerializer.Deserialize<List<DisruptionDto>>(json, Json) ?? [];

    private static ScenarioResultDto? Read(Scenario s) => s.ResultJson is null ? null : JsonSerializer.Deserialize<ScenarioResultDto>(s.ResultJson, Json);

    private static DisruptionDto ToDto(DisruptionWindow w) =>
        new(w.Id, w.Kind.ToString(), w.Label, w.LaneId, w.WarehouseId, w.Category?.ToString(), w.Percent, w.StartsAt, w.EndsAt);

    private async Task<ScenarioDetailDto> ToDetailAsync(Scenario s, CancellationToken ct)
    {
        // A live workspace runs what-ifs only: injecting a scenario would change real records.
        var live = (await workspaceClock.GetAsync(ct)).IsLive;
        var list = ReadDisruptions(s.DisruptionsJson);
        var summary = new ScenarioSummaryDto(s.Id, s.Number, s.Name, s.Description, s.Status.ToString(), s.StartLabel, s.StartTime, s.HorizonDays, list.Count,
            s.LostUnitsControl, s.LostUnitsVariant, s.LostMarginDelta, s.CreatedByName, s.CreatedAt, s.RunMs);
        return new ScenarioDetailDto(summary, list, Read(s), s.Error, !live && s.Status == ScenarioStatus.Completed && tenant.HasPermission(Permissions.SimulationRun));
    }
}
