using Metaspatial.Domain.Access;
using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Logistics;

/// <summary>One GPS reading from a driver's phone. Speed is km/h; heading is degrees clockwise from north.</summary>
public sealed record GpsReading(double Latitude, double Longitude, double AccuracyM, double? SpeedKmh, double? Heading, DateTimeOffset RecordedAt);

/// <summary>
/// Location sharing for one trip. The driver opens a private link whose random token is stored only as a SHA-256 hash, and
/// nothing is recorded until they choose to start. Holds the latest position; the route driven is kept as <see cref="VehiclePosition"/>.
/// </summary>
public sealed class TrackingSession : Entity, IWorkspaceScoped
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    /// <summary>Readings less precise than this (cell-tower or IP guesses) would put the truck in the wrong town.</summary>
    public const double MaxAccuracyM = 2000;
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(5);

    private TrackingSession() { }

    private TrackingSession(Guid workspaceId, Guid shipmentId)
    {
        WorkspaceId = workspaceId;
        ShipmentId = shipmentId;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid ShipmentId { get; private set; }
    public string TokenHash { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    /// <summary>Set while the driver is sharing; null before they start and after they stop.</summary>
    public DateTimeOffset? SharingSince { get; private set; }
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public double? AccuracyM { get; private set; }
    public double? SpeedKmh { get; private set; }
    public double? Heading { get; private set; }
    public DateTimeOffset? RecordedAt { get; private set; }

    /// <summary>Creates a session and returns the token to put in the link (never stored).</summary>
    public static (TrackingSession Session, string Token) Create(Guid workspaceId, Guid shipmentId, DateTimeOffset now)
    {
        var s = new TrackingSession(workspaceId, shipmentId);
        return (s, s.Renew(now));
    }

    /// <summary>Issues a fresh link. The old one stops working, so whoever holds the new one has to start sharing again.</summary>
    public string Renew(DateTimeOffset now)
    {
        var token = UserInvitation.NewToken();
        TokenHash = UserInvitation.Hash(token);
        CreatedAt = now;
        ExpiresAt = now + Lifetime;
        SharingSince = null;
        return token;
    }

    public void Start(DateTimeOffset now) => SharingSince ??= now;
    public void Stop() => SharingSince = null;

    /// <summary>Takes a reading if it is usable and newer than the last one; returns the point to keep, or null if it was skipped.</summary>
    public VehiclePosition? Accept(GpsReading r, DateTimeOffset tripDepartedAt, DateTimeOffset now)
    {
        if (SharingSince is null) throw new DomainException("Location sharing has not been started for this trip.");
        Guard.Coordinates(r.Latitude, r.Longitude);
        // Written so that NaN is refused too.
        if (!(r.AccuracyM is >= 0 and <= MaxAccuracyM)) return null;
        // A phone clock running ahead must not block every later reading.
        var at = r.RecordedAt > now ? now : r.RecordedAt.ToUniversalTime();
        if (at < tripDepartedAt || (RecordedAt is { } last && at - last < MinInterval)) return null;
        Latitude = r.Latitude;
        Longitude = r.Longitude;
        AccuracyM = r.AccuracyM;
        SpeedKmh = r.SpeedKmh is >= 0 and <= 250 ? r.SpeedKmh : null;
        Heading = r.Heading is >= 0 and <= 360 ? r.Heading : null;
        RecordedAt = at;
        return new VehiclePosition(WorkspaceId, ShipmentId, r.Latitude, r.Longitude, at, now);
    }
}

/// <summary>A point on the route a truck actually drove. Deleted automatically after the retention period.</summary>
public sealed class VehiclePosition : Entity, IWorkspaceScoped
{
    private VehiclePosition() { }

    internal VehiclePosition(Guid workspaceId, Guid shipmentId, double latitude, double longitude, DateTimeOffset recordedAt, DateTimeOffset receivedAt)
    {
        WorkspaceId = workspaceId;
        ShipmentId = shipmentId;
        Latitude = latitude;
        Longitude = longitude;
        RecordedAt = recordedAt;
        ReceivedAt = receivedAt;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid ShipmentId { get; private set; }
    public double Latitude { get; private set; }
    public double Longitude { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }
    public DateTimeOffset ReceivedAt { get; private set; }
}
