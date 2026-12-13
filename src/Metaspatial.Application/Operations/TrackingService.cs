using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Simulation;
using Metaspatial.Contracts.Tracking;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Logistics;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Operations;

public sealed record TrackingOptions(int RetentionDays);

/// <summary>Pushes a truck's new position to the members watching the workspace.</summary>
public interface ITrackingNotifier
{
    Task PublishAsync(Guid workspaceId, PositionUpdateDto update, CancellationToken ct);
}

/// <summary>
/// GPS from the driver's phone (live workspaces). A dispatcher makes a private link for a trip on the road; the driver opens it
/// and starts sharing. The link's token is the only credential the phone has, it reaches that one trip and nothing else, and
/// it stops working when the shipment is delivered.
/// </summary>
public sealed class TrackingService(IAppDbContext db, TenantContext tenant, WorkspaceClock clock, SimulationLocks locks, IAuditLog audit,
    ITrackingNotifier notifier, TrackingOptions options)
{
    public const int MaxReadings = 100;
    private const int MaxRoutePoints = 500;

    // ── Dispatcher ──

    /// <summary>Makes the trip's link, or replaces it (the previous link stops working).</summary>
    public async Task<TrackingLinkDto> CreateLinkAsync(Guid shipmentId, CancellationToken ct)
    {
        var time = await clock.RequireLiveAsync(ct);
        var wsId = tenant.RequireWorkspace();
        using var _ = await locks.AcquireAsync(wsId, ct);
        var shipment = await db.Shipments.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shipmentId, ct) ?? throw new NotFoundException("Shipment not found.");
        if (!OnTheRoad(shipment))
            throw new DomainException($"{shipment.Number} is not on the road ({shipment.Status}). Mark it departed first, then create the tracking link.");
        var session = await db.TrackingSessions.FirstOrDefaultAsync(t => t.ShipmentId == shipmentId, ct);
        var replaced = session is not null;
        string token;
        if (session is null)
        {
            (session, token) = TrackingSession.Create(wsId, shipmentId, time.Now);
            db.TrackingSessions.Add(session);
        }
        else token = session.Renew(time.Now);
        audit.Record("tracking.link_created", "Shipment", shipmentId.ToString(), AuditOutcome.Success,
            after: new { shipment.Number, session.ExpiresAt, replacedEarlierLink = replaced });
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(wsId, Update(session), ct);
        return new TrackingLinkDto($"/track#{token}", session.ExpiresAt);
    }

    /// <summary>The route driven so far, oldest first, thinned evenly for long trips.</summary>
    public async Task<IReadOnlyList<RoutePointDto>> RouteAsync(Guid shipmentId, CancellationToken ct)
    {
        var points = await db.VehiclePositions.AsNoTracking().Where(p => p.ShipmentId == shipmentId).OrderBy(p => p.RecordedAt)
            .Select(p => new RoutePointDto(p.Latitude, p.Longitude, p.RecordedAt)).ToListAsync(ct);
        if (points.Count <= MaxRoutePoints) return points;
        var step = (points.Count - 1) / (double)(MaxRoutePoints - 1);
        return Enumerable.Range(0, MaxRoutePoints).Select(i => points[(int)Math.Round(i * step)]).ToList();
    }

    // ── Driver's phone (anonymous; the token decides the trip) ──

    public async Task<DriverTripDto> TripAsync(string? token, CancellationToken ct)
    {
        var (session, shipment) = await OpenAsync(token, ct);
        var sites = await db.Warehouses.AsNoTracking().Where(w => w.Id == shipment.OriginWarehouseId || w.Id == shipment.DestinationWarehouseId)
            .ToDictionaryAsync(w => w.Id, w => w.Name, ct);
        var vehicle = await db.Vehicles.AsNoTracking().Where(v => v.Id == shipment.VehicleId).Select(v => v.Registration).SingleAsync(ct);
        var company = await db.Workspaces.AsNoTracking().Where(w => w.Id == session.WorkspaceId).Select(w => w.Organization!.Name).SingleAsync(ct);
        return new DriverTripDto(shipment.Number, company, vehicle, sites[shipment.OriginWarehouseId], sites[shipment.DestinationWarehouseId],
            shipment.Eta, session.ExpiresAt, options.RetentionDays, session.SharingSince is not null);
    }

    public async Task SetSharingAsync(string? token, bool sharing, CancellationToken ct)
    {
        var (session, shipment) = await OpenAsync(token, ct);
        if (sharing == session.SharingSince is not null) return;
        if (sharing) session.Start(clock.UtcNow); else session.Stop();
        audit.Record(sharing ? "tracking.started" : "tracking.stopped", "Shipment", shipment.Id.ToString(), AuditOutcome.Success, after: new { shipment.Number });
        await db.SaveChangesAsync(ct);
        await notifier.PublishAsync(session.WorkspaceId, Update(session), ct);
    }

    /// <summary>Takes a batch, because a phone queues readings while it has no signal and sends them when it is back.</summary>
    public async Task<ReportPositionsResult> ReportAsync(string? token, ReportPositionsRequest request, CancellationToken ct)
    {
        if (request.Readings is not { Count: > 0 and <= MaxReadings }) throw new DomainException($"Send between 1 and {MaxReadings} readings.");
        var (wsId, _) = await FindAsync(token, ct);
        // Serialised with delivery and with a retry of the same batch.
        using var gate = await locks.AcquireAsync(wsId, ct);
        var (session, shipment) = await OpenAsync(token, ct);
        var now = clock.UtcNow;
        var accepted = request.Readings.OrderBy(r => r.RecordedAt)
            .Select(r => session.Accept(new GpsReading(r.Latitude, r.Longitude, r.AccuracyM, r.SpeedKmh, r.Heading, r.RecordedAt), shipment.DepartedAt!.Value, now))
            .OfType<VehiclePosition>().ToList();
        if (accepted.Count > 0)
        {
            db.VehiclePositions.AddRange(accepted);
            await db.SaveChangesAsync(ct);
            await notifier.PublishAsync(wsId, Update(session), ct);
        }
        return new ReportPositionsResult(accepted.Count, request.Readings.Count - accepted.Count);
    }

    // ── Retention ──

    /// <summary>Deletes every stored location older than the retention period, in all workspaces.</summary>
    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var cutoff = now.AddDays(-options.RetentionDays);
        var points = await db.VehiclePositions.IgnoreQueryFilters().Where(p => p.RecordedAt < cutoff).ExecuteDeleteAsync(ct);
        await db.TrackingSessions.IgnoreQueryFilters().Where(t => t.RecordedAt < cutoff || (t.RecordedAt == null && t.ExpiresAt < now)).ExecuteDeleteAsync(ct);
        return points;
    }

    // ── Helpers ──

    public static GpsFixDto? Fix(TrackingSession t) => t is { Latitude: { } lat, Longitude: { } lon, RecordedAt: { } at }
        ? new GpsFixDto(lat, lon, t.AccuracyM ?? 0, t.SpeedKmh, t.Heading, at, t.SharingSince is not null) : null;

    public static TrackingStatusDto Status(TrackingSession t) =>
        new(t.SharingSince is not null ? "Sharing" : t.RecordedAt is null ? "Waiting" : "Stopped", t.RecordedAt);

    private static PositionUpdateDto Update(TrackingSession t) => new(t.ShipmentId, Fix(t), Status(t));

    private static bool OnTheRoad(Shipment s) => s.Status is ShipmentStatus.InTransit or ShipmentStatus.Delayed;

    private async Task<(Guid WorkspaceId, Guid ShipmentId)> FindAsync(string? token, CancellationToken ct)
    {
        if (token is { Length: > 0 and <= 200 })
        {
            var hash = UserInvitation.Hash(token);
            // The only cross-tenant read here: the token is what decides the workspace.
            var t = await db.TrackingSessions.IgnoreQueryFilters().AsNoTracking().Where(x => x.TokenHash == hash)
                .Select(x => new { x.WorkspaceId, x.ShipmentId, x.ExpiresAt }).SingleOrDefaultAsync(ct);
            if (t is not null && t.ExpiresAt > clock.UtcNow) return (t.WorkspaceId, t.ShipmentId);
        }
        throw new NotFoundException("This tracking link no longer works. Ask your dispatcher for a new one.");
    }

    private async Task<(TrackingSession Session, Shipment Shipment)> OpenAsync(string? token, CancellationToken ct)
    {
        var (wsId, shipmentId) = await FindAsync(token, ct);
        // Whoever is signed in on this browser, the request acts as the driver of this one trip.
        tenant.SetSystemWorkspace(wsId, "Driver");
        var shipment = await db.Shipments.AsNoTracking().SingleAsync(s => s.Id == shipmentId, ct);
        if (!OnTheRoad(shipment)) throw new NotFoundException("This trip is finished, so location sharing has ended. Thank you!");
        return (await db.TrackingSessions.SingleAsync(t => t.ShipmentId == shipmentId, ct), shipment);
    }
}
