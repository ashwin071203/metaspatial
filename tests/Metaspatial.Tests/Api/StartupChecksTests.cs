using Metaspatial.Api.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Metaspatial.Tests.Api;

public class StartupChecksTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Metaspatial.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static readonly (string, string?)[] Good =
    [
        ("ConnectionStrings:Metaspatial", "Host=db;Database=metaspatial;Username=metaspatial;Password=Xq7!kd92LmPz4rTw"),
        ("DataProtection:KeysPath", "/var/metaspatial/keys"),
    ];

    [Fact]
    public void A_sound_production_configuration_passes()
    {
        Assert.Empty(StartupChecks.Problems(Config(Good), new Env("Production")));
        StartupChecks.Enforce(Config(Good), new Env("Production"), NullLogger.Instance);
    }

    [Fact]
    public void Production_refuses_demo_data_placeholder_passwords_and_missing_keys()
    {
        var config = Config(
            ("ConnectionStrings:Metaspatial", "Host=db;Database=metaspatial;Username=metaspatial;Password=change-me-postgres"),
            ("Seed:Demo", "true"),
            ("Setup:Code", "short"),
            ("Setup:RequireCode", "false"));

        var problems = StartupChecks.Problems(config, new Env("Production"));

        Assert.Equal(5, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("Setup:RequireCode", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Seed:Demo", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("database password", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("DataProtection:KeysPath", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Setup:Code", StringComparison.Ordinal));
        var ex = Assert.Throws<InvalidOperationException>(() => StartupChecks.Enforce(config, new Env("Production"), NullLogger.Instance));
        Assert.Contains("will not start", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_deliberate_public_showcase_may_host_the_demo_in_production()
    {
        var config = Config([.. Good, ("Seed:Demo", "true"), ("Demo:OneClick", "true")]);
        Assert.Empty(StartupChecks.Problems(config, new Env("Production")));
    }

    [Fact]
    public void Staging_allows_the_demo_and_only_warns()
    {
        var config = Config(("ConnectionStrings:Metaspatial", "Host=db;Password=postgres"), ("Seed:Demo", "true"));

        Assert.Empty(StartupChecks.Problems(config, new Env("Staging")));
        StartupChecks.Enforce(Config(("Setup:Code", "abc")), new Env("Staging"), NullLogger.Instance); // warns, does not throw
    }

    [Fact]
    public void The_setup_code_is_required_unless_turned_off()
    {
        var required = new Metaspatial.Infrastructure.Identity.SetupCode(Config(("Setup:Code", "ABCD-EFGH-JKLM")));
        Assert.True(required.Required);
        Assert.False(required.Matches("", isLocalRequest: true));
        Assert.True(required.Matches("abcdefghjklm", isLocalRequest: false));

        var off = new Metaspatial.Infrastructure.Identity.SetupCode(Config(("Setup:RequireCode", "false")));
        Assert.False(off.Required);
        Assert.True(off.Matches("", isLocalRequest: true));
        // Turning the code off never waives it for requests from another machine.
        Assert.True(off.RequiredFor(isLocalRequest: false));
        Assert.False(off.Matches("", isLocalRequest: false));
    }

    [Fact]
    public void A_key_that_is_not_an_anthropic_key_is_refused_in_production()
    {
        var config = Config([.. Good, ("ANTHROPIC_API_KEY", "paste-key-here")]);
        Assert.Single(StartupChecks.Problems(config, new Env("Production")));
    }
}
