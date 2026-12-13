using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Metaspatial.Api.Endpoints;
using Metaspatial.Api.Security;
using Metaspatial.Api.Directives;
using Metaspatial.Api.Simulation;
using Metaspatial.Application.Directives;
using Metaspatial.Application.Proposals;
using Metaspatial.Application.Simulation;
using Metaspatial.Application;
using Metaspatial.Application.Access;
using Metaspatial.Infrastructure;
using Metaspatial.Infrastructure.Identity;
using Metaspatial.Infrastructure.Persistence;
using Metaspatial.Infrastructure.Seeding;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration).Enrich.FromLogContext());

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

// Persist cookie-encryption keys so sessions survive restarts (mounted volume in containers).
var keysPath = builder.Configuration["DataProtection:KeysPath"];
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("metaspatial");
if (!string.IsNullOrWhiteSpace(keysPath)) dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));

// Only behind the bundled nginx proxy (ReverseProxy:Enabled, set in docker-compose; the API port is not published there):
// trust its forwarded headers so rate limiting sees the real client IP.
var behindProxy = builder.Configuration.GetValue("ReverseProxy:Enabled", false);
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    if (behindProxy) { o.KnownIPNetworks.Clear(); o.KnownProxies.Clear(); }
});

builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "metaspatial.session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = true;
    // An API never redirects to a login page.
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
});
// Re-check the security stamp every minute (default 30): a password reset or change ends other sessions within a minute.
// Showcase mode: one-click sign-in to the demo company (needs Seed:Demo). See DemoShowcase.
builder.Services.AddSingleton(sp => { var c = sp.GetRequiredService<IConfiguration>(); return new DemoShowcase(c.GetValue("Seed:Demo", false) && c.GetValue("Demo:OneClick", false)); });
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));
builder.Services.AddAuthorization();

var loginPermits = builder.Configuration.GetValue("RateLimiting:LoginPerMinute", 10);
var aiPermits = builder.Configuration.GetValue("RateLimiting:AiPerMinute", 10);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPermits, Window = TimeSpan.FromMinutes(1) }));
    // Each AI reading is a paid model call; cap it per user.
    o.AddPolicy("ai", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = aiPermits, Window = TimeSpan.FromMinutes(1) }));
    // A driver's phone sends every 15 seconds. Per address, with room for several drivers behind one mobile-network address.
    o.AddPolicy("tracking", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ProblemExceptionHandler>();
builder.Services.AddScoped<WorkspaceAccessFilter>();
builder.Services.AddOpenApi();
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<ISimulationNotifier, SignalRSimulationNotifier>();
builder.Services.AddSingleton<Metaspatial.Application.Operations.ITrackingNotifier, SignalRTrackingNotifier>();
// How long drivers' GPS positions are kept.
builder.Services.AddSingleton(new Metaspatial.Application.Operations.TrackingOptions(Math.Clamp(builder.Configuration.GetValue("Tracking:RetentionDays", 30), 1, 365)));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<WorkspacePresence>();
if (builder.Configuration.GetValue("Simulation:HostEnabled", true)) builder.Services.AddHostedService<SimulationHost>();
builder.Services.AddSingleton<DirectiveRunner>();
builder.Services.AddSingleton<IDirectiveQueue>(sp => sp.GetRequiredService<DirectiveRunner>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<DirectiveRunner>());
if (builder.Configuration.GetValue("Simulation:HostEnabled", true)) builder.Services.AddHostedService<Metaspatial.Api.Simulation.DemandRefreshHost>();
if (builder.Configuration.GetValue("Simulation:HostEnabled", true)) builder.Services.AddHostedService<TrackingRetentionHost>();
builder.Services.AddSingleton<IDirectiveNotifier, SignalRDirectiveNotifier>();
builder.Services.AddSingleton<Metaspatial.Api.Intelligence.IntelligenceRunner>();
builder.Services.AddSingleton<Metaspatial.Application.Intelligence.IIntelligenceQueue>(sp => sp.GetRequiredService<Metaspatial.Api.Intelligence.IntelligenceRunner>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<Metaspatial.Api.Intelligence.IntelligenceRunner>());
builder.Services.AddSingleton<IProposalNotifier, SignalRProposalNotifier>();

var app = builder.Build();

// Refuse to serve with a configuration that is unsafe in production (demo seed, placeholder passwords, ephemeral keys).
StartupChecks.Enforce(app.Configuration, app.Environment, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Metaspatial.Startup"));

if (app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();
}

// An empty installation is claimed through first-run setup, which needs the setup code. Print it where only the operator sees it.
await using (var scope = app.Services.CreateAsyncScope())
{
    var startupLog = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Metaspatial.Setup");
    try
    {
        if (!await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.AnyAsync())
        {
            var code = scope.ServiceProvider.GetRequiredService<SetupCode>();
            if (!code.Required) startupLog.LogWarning("No organization exists yet. Open the web app to run first-run setup (no setup code needed: Setup:RequireCode is off).");
            else if (code.IsConfigured) startupLog.LogWarning("No organization exists yet. Open the web app to run first-run setup with the configured Setup:Code.");
            else startupLog.LogWarning("No organization exists yet. Open the web app to run first-run setup. Setup code: {SetupCode}", code.Value);
        }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        startupLog.LogWarning(ex, "Could not check whether first-run setup is needed (is the database migrated?).");
    }
}

if (behindProxy) app.UseForwardedHeaders();
// Request logging wraps the exception handler, so it records the status actually returned (403, 422, ...) rather than
// treating every handled business error as a 500. Unhandled errors are logged with their stack by the handler itself.
app.UseSerilogRequestLogging(o => o.GetLevel = (ctx, _, ex) =>
    ex is not null || ctx.Response.StatusCode >= 500 ? Serilog.Events.LogEventLevel.Error
    : ctx.Response.StatusCode >= 400 ? Serilog.Events.LogEventLevel.Warning : Serilog.Events.LogEventLevel.Information);
app.UseExceptionHandler();

// Correlation id for tracing a request across logs and audit records.
app.Use(async (ctx, next) =>
{
    var id = ctx.Request.Headers["X-Correlation-Id"].FirstOrDefault() is { Length: > 0 and <= 64 } h ? h : ctx.TraceIdentifier;
    ctx.Response.Headers["X-Correlation-Id"] = id;
    ctx.RequestServices.GetRequiredService<TenantContext>().CorrelationId = id;
    using (Serilog.Context.LogContext.PushProperty("CorrelationId", id)) await next();
});

// Single-container hosting (e.g. Render): when the built web app is in wwwroot, the API serves it on the same origin, in
// place of nginx. Compose and development keep nginx / the Vite dev server, and have no wwwroot.
var spaRoot = Path.Combine(app.Environment.ContentRootPath, "wwwroot");
var serveSpa = File.Exists(Path.Combine(spaRoot, "index.html"));
static bool IsServerPath(PathString p) => p.StartsWithSegments("/api") || p.StartsWithSegments("/health") || p.StartsWithSegments("/openapi");

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
    ctx.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    ctx.Response.Headers["Permissions-Policy"] = ctx.Request.Path == "/track"
        ? "camera=(), microphone=(), geolocation=(self), payment=(), usb=()" // the driver's page, and only it, may ask for a location
        : "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
    // The API only returns JSON and CSV: nothing it serves should ever run script or be framed. The development API
    // reference page (/api/docs) is a real page and keeps the browser default.
    // The web app's pages get the same policy nginx sets (web/security-headers.conf).
    if (serveSpa && !IsServerPath(ctx.Request.Path))
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self'; worker-src 'self' blob:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    else if (!ctx.Request.Path.StartsWithSegments("/api/docs") && !ctx.Request.Path.StartsWithSegments("/openapi"))
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    await next();
});
if (!app.Environment.IsDevelopment()) app.UseHsts();

if (serveSpa)
{
    // Hashed bundles under /assets never change; everything else is revalidated so a deploy is picked up at once.
    app.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = c => c.Context.Response.Headers.CacheControl =
            c.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
    });
}

app.UseAuthentication();

// CSRF defence for cookie auth: state-changing API calls must carry a custom header, which browsers
// cannot attach cross-origin without a CORS preflight (and no cross-origin CORS is allowed).
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
        && !HttpMethods.IsOptions(ctx.Request.Method) && !ctx.Request.Headers.ContainsKey("X-Metaspatial-Client"))
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { title = "Missing X-Metaspatial-Client header." });
        return;
    }
    if (ctx.User.Identity?.IsAuthenticated == true && ctx.User.GetUserId() is { } uid)
        ctx.RequestServices.GetRequiredService<TenantContext>()
            .SetUser(uid, ctx.User.FindFirstValue(AppClaimsFactory.DisplayNameClaim) ?? ctx.User.Identity.Name ?? "user");
    await next();
});

app.UseRateLimiter();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference("/api/docs", o => o.WithTitle("METASPATIAL API"));
}

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "healthy" }) : Results.Problem(statusCode: 503, title: "Database unavailable"))
    .AllowAnonymous().ExcludeFromDescription();

app.MapAuthEndpoints();
app.MapSystemEndpoints();
app.MapWorkspaceEndpoints();
app.MapTrackingEndpoints();
app.MapHub<WorkspaceHub>(WorkspaceHub.Path);

if (serveSpa)
{
    // Client-side routes (/login, /w/{id}/twin, ...) load the app shell. Unknown API paths stay 404s, never HTML.
    var indexHtml = Path.Combine(spaRoot, "index.html");
    app.MapFallback(async ctx =>
    {
        if (IsServerPath(ctx.Request.Path) || !(HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache";
        await ctx.Response.SendFileAsync(indexHtml);
    }).AllowAnonymous();
}

app.Run();

public partial class Program;
