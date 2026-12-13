using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Metaspatial.Application.Operations;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Contracts.Network;
using Metaspatial.Contracts.Operations;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Contracts.Tracking;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Metaspatial.Tests.Api;

/// <summary>
/// GPS from the driver's phone: a dispatcher's private link reaches one trip only, nothing is stored before the driver starts,
/// the twin shows the real position, and the link dies with the delivery.
/// </summary>
public class TrackingTests(FreshInstallFactory app) : IClassFixture<FreshInstallFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<T> Read<T>(HttpResponseMessage res)
    {
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task Status(HttpResponseMessage res, HttpStatusCode expected, string? contains = null)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {body}");
        if (contains is not null) Assert.Contains(contains, body);
    }

    private static async Task Import(HttpClient c, string path, string csv) =>
        Assert.True((await Read<ImportResultDto>(await c.PostAsync(path, new StringContent(csv, Encoding.UTF8, "text/csv")))).Applied);

    private async Task<HttpClient> Member(HttpClient admin, Guid ws, string roleKey)
    {
        var roles = (await admin.GetFromJsonAsync<List<RoleDto>>($"/api/v1/workspaces/{ws}/admin/roles", Json))!;
        var link = await Read<InvitationLinkDto>(await admin.PostAsJsonAsync($"/api/v1/workspaces/{ws}/admin/invitations",
            new InviteMemberRequest($"{roleKey}-{Guid.NewGuid():N}@acme.test", $"{roleKey} person", roles.Single(r => r.Key == roleKey).Id)));
        var c = app.Client();
        await Read<MeResponse>(await c.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new AcceptInvitationRequest(link.LinkPath["/invite/".Length..], "Member-Pass-2026!")));
        return c;
    }

    /// <summary>A phone: no session, only the token from the link.</summary>
    private HttpClient Phone(TrackingLinkDto link)
    {
        Assert.StartsWith("/track#", link.LinkPath);
        var c = app.Client();
        c.DefaultRequestHeaders.Add("X-Tracking-Token", link.LinkPath["/track#".Length..]);
        return c;
    }

    private static Task<HttpResponseMessage> Send(HttpClient phone, params GpsReadingDto[] readings) =>
        phone.PostAsJsonAsync("/api/v1/tracking/positions", new ReportPositionsRequest(readings));

    private static GpsReadingDto At(double lat, double lon, DateTimeOffset at, double accuracy = 12, double? speed = 54, double? heading = 200) =>
        new(lat, lon, accuracy, speed, heading, at);

    [Fact]
    public async Task A_driver_link_tracks_one_trip_from_start_to_delivery()
    {
        var (admin, ws) = await app.AdminAsync();
        var m = $"/api/v1/workspaces/{ws}/master/imports";
        await Import(admin, $"{m}/categories", "name\nTelevisions\n");
        await Import(admin, $"{m}/sites",
            "code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n");
        await Import(admin, $"{m}/lanes", "origin_code,destination_code,distance_km,transit_hours,toll_per_trip\nCHN-HUB,MDU-DC,460,9,900\n");
        await Import(admin, $"{m}/vehicles", "registration,type,capacity_m3,payload_kg,cost_per_km,home_site_code\nTN 01 AB 1,Truck20Ft,30,7000,40,CHN-HUB\n");
        await Import(admin, $"{m}/products", "sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55in TV,Televisions,100,150,0.2\n");
        var dispatcher = await Member(admin, ws, "logistics");
        var buyer = await Member(admin, ws, "procurement");
        await Import(buyer, $"/api/v1/workspaces/{ws}/inventory/imports/opening-stock", "site_code,sku,quantity\nCHN-HUB,TV-55,100\n");

        // A live workspace's clock is real time, not the moment the workspace was created.
        var clock = (await dispatcher.GetFromJsonAsync<SimulationStateDto>($"/api/v1/workspaces/{ws}/simulation", Json))!;
        Assert.True(clock.IsLive && !clock.Running);
        Assert.InRange(clock.SimulationTime, DateTimeOffset.UtcNow.AddSeconds(-5), DateTimeOffset.UtcNow.AddSeconds(5));

        var sites = (await dispatcher.GetFromJsonAsync<List<SiteDto>>($"/api/v1/workspaces/{ws}/master/sites", Json))!;
        Guid hub = sites.Single(s => s.Code == "CHN-HUB").Id, dc = sites.Single(s => s.Code == "MDU-DC").Id;
        var log = $"/api/v1/workspaces/{ws}/logistics";
        var options = (await dispatcher.GetFromJsonAsync<DispatchOptionsDto>($"{log}/dispatch-options/{hub}", Json))!;
        var shipment = await Read<LogisticsShipmentDto>(await dispatcher.PostAsJsonAsync($"{log}/dispatches",
            new DispatchRequest(hub, dc, options.FreeVehicles.Single().Id, 0, [new DispatchLineDto(options.Stock.Single().ProductId, 30)])));
        var linkUrl = $"{log}/shipments/{shipment.Id}/tracking-link";

        // Only for a trip on the road, and only by someone who manages logistics.
        Assert.False(shipment.CanTrack);
        await Status(await dispatcher.PostAsync(linkUrl, null), HttpStatusCode.UnprocessableEntity, "Mark it departed first");
        shipment = await Read<LogisticsShipmentDto>(await dispatcher.PostAsync($"{log}/shipments/{shipment.Id}/depart", null));
        Assert.True(shipment.CanTrack);
        await Status(await buyer.PostAsync(linkUrl, null), HttpStatusCode.Forbidden);
        var old = Phone(await Read<TrackingLinkDto>(await dispatcher.PostAsync(linkUrl, null)));
        var phone = Phone(await Read<TrackingLinkDto>(await dispatcher.PostAsync(linkUrl, null)));

        // A replaced, unknown or missing token reaches nothing, and the token opens nothing but the trip.
        await Status(await old.GetAsync("/api/v1/tracking/trip"), HttpStatusCode.NotFound, "no longer works");
        await Status(await Phone(new TrackingLinkDto("/track#guess", default)).GetAsync("/api/v1/tracking/trip"), HttpStatusCode.NotFound);
        await Status(await app.Client().GetAsync("/api/v1/tracking/trip"), HttpStatusCode.NotFound);
        await Status(await phone.GetAsync(log), HttpStatusCode.Unauthorized);

        var trip = await Read<DriverTripDto>(await phone.GetAsync("/api/v1/tracking/trip"));
        Assert.Equal((shipment.Number, "Acme Distribution", "TN 01 AB 1", "Chennai Hub", "Madurai DC", 30, false),
            (trip.Number, trip.Company, trip.VehicleRegistration, trip.FromName, trip.ToName, trip.RetentionDays, trip.Sharing));

        // Nothing is taken before the driver starts, and until a position arrives the twin has no GPS to show.
        var now = DateTimeOffset.UtcNow;
        await Status(await Send(phone, At(12.9, 80.1, now)), HttpStatusCode.UnprocessableEntity, "not been started");
        async Task<ShipmentDto> Twin() => (await dispatcher.GetFromJsonAsync<NetworkSnapshotDto>($"/api/v1/workspaces/{ws}/network", Json))!.Shipments.Single();
        async Task<TrackingStatusDto?> Board() => (await dispatcher.GetFromJsonAsync<LogisticsOverviewDto>(log, Json))!.OpenShipments.Single().Tracking;
        Assert.Null((await Twin()).Gps);
        Assert.Equal("Waiting", (await Board())!.State);
        await Status(await phone.PostAsync("/api/v1/tracking/start", null), HttpStatusCode.NoContent);
        Assert.Equal("Sharing", (await Board())!.State);

        // Unusable readings are skipped or refused: before departure, too imprecise, impossible coordinates.
        var skipped = await Read<ReportPositionsResult>(await Send(phone, At(12.9, 80.1, now.AddHours(-3)), At(12.9, 80.1, now, accuracy: 25_000)));
        Assert.Equal((0, 2), (skipped.Accepted, skipped.Skipped));
        await Status(await Send(phone, At(95, 80.1, now)), HttpStatusCode.UnprocessableEntity, "Latitude");
        await Status(await Send(phone), HttpStatusCode.UnprocessableEntity);
        Assert.Null((await Twin()).Gps);

        // A good one lands on the twin. A clock running ahead is corrected, a repeat is skipped, and odd speeds are dropped.
        var sent = At(12.5, 79.9, now.AddHours(1), speed: 900);
        Assert.Equal(1, (await Read<ReportPositionsResult>(await Send(phone, sent))).Accepted);
        Assert.Equal(0, (await Read<ReportPositionsResult>(await Send(phone, sent))).Accepted);
        var gps = (await Twin()).Gps!;
        Assert.Equal((12.5, 79.9, (double?)null, (double?)200, true), (gps.Latitude, gps.Longitude, gps.SpeedKmh, gps.Heading, gps.Sharing));
        Assert.True(gps.RecordedAt <= DateTimeOffset.UtcNow);
        Assert.Equal(12.5, Assert.Single((await dispatcher.GetFromJsonAsync<List<RoutePointDto>>($"{log}/shipments/{shipment.Id}/route", Json))!).Latitude);

        // Stopping keeps the last known place but says so, and nothing more is taken.
        await Status(await phone.PostAsync("/api/v1/tracking/stop", null), HttpStatusCode.NoContent);
        Assert.False((await Twin()).Gps!.Sharing);
        await Status(await Send(phone, At(12.4, 79.8, DateTimeOffset.UtcNow)), HttpStatusCode.UnprocessableEntity);
        await Status(await phone.PostAsync("/api/v1/tracking/start", null), HttpStatusCode.NoContent);

        // Delivery ends it.
        await Read<LogisticsShipmentDto>(await dispatcher.PostAsync($"{log}/shipments/{shipment.Id}/deliver", null));
        await Status(await Send(phone, At(9.93, 78.12, DateTimeOffset.UtcNow)), HttpStatusCode.NotFound, "finished");
        await Status(await phone.GetAsync("/api/v1/tracking/trip"), HttpStatusCode.NotFound, "finished");
        await Status(await dispatcher.PostAsync(linkUrl, null), HttpStatusCode.UnprocessableEntity);

        // Only a hash of the token is stored, and locations past the retention period are deleted.
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.TrackingSessions.IgnoreQueryFilters().SingleAsync();
        Assert.NotEqual(phone.DefaultRequestHeaders.GetValues("X-Tracking-Token").Single(), stored.TokenHash);
        var service = scope.ServiceProvider.GetRequiredService<TrackingService>();
        Assert.Equal(0, await service.PurgeAsync(default));
        await db.VehiclePositions.IgnoreQueryFilters().ExecuteUpdateAsync(u => u.SetProperty(p => p.RecordedAt, DateTimeOffset.UtcNow.AddDays(-31)));
        await db.TrackingSessions.IgnoreQueryFilters().ExecuteUpdateAsync(u => u.SetProperty(p => p.RecordedAt, DateTimeOffset.UtcNow.AddDays(-31)));
        Assert.Equal(1, await service.PurgeAsync(default));
        Assert.False(await db.TrackingSessions.IgnoreQueryFilters().AnyAsync());
    }
}

/// <summary>The demo's shipments are simulated, so they cannot be tracked.</summary>
[Collection(ApiCollection.Name)]
public class TrackingDemoTests(ApiFactory app)
{
    [Fact]
    public async Task Simulated_shipments_have_no_driver_links()
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var c = await app.LoginAsync("logistics@southern.example");
        var ws = (await c.GetFromJsonAsync<MeResponse>("/api/v1/auth/me", json))!.Memberships[0].WorkspaceId;
        var board = (await c.GetFromJsonAsync<LogisticsOverviewDto>($"/api/v1/workspaces/{ws}/logistics", json))!;
        Assert.All(board.OpenShipments, s => Assert.False(s.CanTrack));
        var res = await c.PostAsync($"/api/v1/workspaces/{ws}/logistics/shipments/{board.OpenShipments[0].Id}/tracking-link", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("simulated workspace", await res.Content.ReadAsStringAsync());
    }
}
