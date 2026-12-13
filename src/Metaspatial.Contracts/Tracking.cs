namespace Metaspatial.Contracts.Tracking;

/// <summary>A truck's latest GPS position. Speed is km/h, heading degrees clockwise from north.</summary>
public sealed record GpsFixDto(double Latitude, double Longitude, double AccuracyM, double? SpeedKmh, double? Heading, DateTimeOffset RecordedAt, bool Sharing);

/// <summary>Location sharing for a trip: "Waiting" (link made, driver has not started), "Sharing" or "Stopped".</summary>
public sealed record TrackingStatusDto(string State, DateTimeOffset? LastSeenAt);

/// <summary>The path carries the token after '#', which browsers never send to a server, so it stays out of access logs.</summary>
public sealed record TrackingLinkDto(string LinkPath, DateTimeOffset ExpiresAt);

public sealed record PositionUpdateDto(Guid ShipmentId, GpsFixDto? Gps, TrackingStatusDto Tracking);

public sealed record RoutePointDto(double Latitude, double Longitude, DateTimeOffset RecordedAt);

// ── The driver's phone ──

public sealed record DriverTripDto(string Number, string Company, string VehicleRegistration, string FromName, string ToName, DateTimeOffset Eta,
    DateTimeOffset LinkExpiresAt, int RetentionDays, bool Sharing);

public sealed record GpsReadingDto(double Latitude, double Longitude, double AccuracyM, double? SpeedKmh, double? Heading, DateTimeOffset RecordedAt);
public sealed record ReportPositionsRequest(IReadOnlyList<GpsReadingDto> Readings);
public sealed record ReportPositionsResult(int Accepted, int Skipped);
