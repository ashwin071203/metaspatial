using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Metaspatial.Application.Directives;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.PostgreSql;

namespace Metaspatial.Tests.Api;

/// <summary>Boots the real API against a disposable PostgreSQL container, migrated and seeded.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DemoPassword = "Test-Demo-Pass-2026!";
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17-alpine").Build();

    /// <summary>The AI assistant every test host uses; tests switch it on and script its answers.</summary>
    public FakeDirectiveAssistant Assistant { get; } = new();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        _ = Server; // force host start (migrate + seed)
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _db.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Metaspatial", _db.GetConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Seed:Demo", "true");
        builder.UseSetting("Seed:DemoPassword", DemoPassword);
        builder.UseSetting("RateLimiting:LoginPerMinute", "1000");
        // Tests drive the clock explicitly (step); the background host would make results time-dependent.
        builder.UseSetting("Simulation:HostEnabled", "false");
        builder.UseSetting("RateLimiting:AiPerMinute", "1000");
        builder.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<IDirectiveAssistant>(Assistant)));
    }

    public async Task<HttpClient> LoginAsync(string email)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        client.DefaultRequestHeaders.Add("X-Metaspatial-Client", "tests");
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = DemoPassword });
        res.EnsureSuccessStatusCode();
        return client;
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
