using Metaspatial.Application.Operations;
using Metaspatial.Contracts.Tracking;

namespace Metaspatial.Api.Endpoints;

/// <summary>
/// What the driver's phone calls. There is no account: the trip's token, sent in a header so that it never appears in a URL or
/// an access log, is the credential.
/// </summary>
public static class TrackingEndpoints
{
    public const string TokenHeader = "X-Tracking-Token";
    private const long MaxBody = 64 * 1024;

    public static void MapTrackingEndpoints(this IEndpointRouteBuilder app)
    {
        var track = app.MapGroup("/api/v1/tracking").WithTags("Driver tracking").AllowAnonymous().RequireRateLimiting("tracking");

        track.MapGet("/trip", (HttpRequest http, TrackingService s, CancellationToken ct) => s.TripAsync(Token(http), ct)).Produces<DriverTripDto>();
        track.MapPost("/start", async (HttpRequest http, TrackingService s, CancellationToken ct) =>
        {
            await s.SetSharingAsync(Token(http), true, ct);
            return Results.NoContent();
        });
        track.MapPost("/stop", async (HttpRequest http, TrackingService s, CancellationToken ct) =>
        {
            await s.SetSharingAsync(Token(http), false, ct);
            return Results.NoContent();
        });
        track.MapPost("/positions", (ReportPositionsRequest req, HttpRequest http, TrackingService s, CancellationToken ct) => s.ReportAsync(Token(http), req, ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBody))
            .Produces<ReportPositionsResult>();
    }

    internal static string? Token(HttpRequest http) => http.Headers[TokenHeader].FirstOrDefault();
}
