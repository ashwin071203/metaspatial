using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Directives;
using Metaspatial.Infrastructure.Ai;
using Metaspatial.Infrastructure.Audit;
using Metaspatial.Infrastructure.Identity;
using Metaspatial.Infrastructure.Persistence;
using Metaspatial.Infrastructure.Seeding;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metaspatial.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("Metaspatial")
            ?? throw new InvalidOperationException("Connection string 'Metaspatial' is not configured.");

        services.AddDbContext<AppDbContext>(o => o
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(3))
            .UseSnakeCaseNamingConvention());
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 10;
                o.Password.RequireNonAlphanumeric = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager()
            .AddClaimsPrincipalFactory<AppClaimsFactory>()
            .AddDefaultTokenProviders();

        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IAuditLog, AuditLog>();
        AddDirectiveAssistant(services, config);
        services.AddScoped<DatabaseSeeder>();
        services.AddSingleton<SetupCode>();
        services.AddScoped<AccountService>();
        return services;
    }

    /// <summary>
    /// Claude reads directives when an API key is configured (ANTHROPIC_API_KEY or ANTHROPIC_AUTH_TOKEN, from the environment or user
    /// secrets; never committed), or when Ai:Enabled is true. Otherwise the built-in parser is the only reader.
    /// </summary>
    private static void AddDirectiveAssistant(IServiceCollection services, IConfiguration config)
    {
        var options = config.GetSection(AiOptions.Section).Get<AiOptions>() ?? new AiOptions();
        var key = config["ANTHROPIC_API_KEY"];
        var hasCredentials = !string.IsNullOrWhiteSpace(key) || !string.IsNullOrWhiteSpace(config["ANTHROPIC_AUTH_TOKEN"]);
        if (!(options.Enabled ?? hasCredentials)) return;

        services.AddSingleton(options);
        services.AddSingleton(_ =>
        {
            var timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            // Without an explicit key the SDK resolves credentials itself (environment, then an `ant auth login` profile).
            return string.IsNullOrWhiteSpace(key)
                ? new Anthropic.AnthropicClient { Timeout = timeout, MaxRetries = 1 }
                : new Anthropic.AnthropicClient { ApiKey = key, Timeout = timeout, MaxRetries = 1 };
        });
        services.Replace(ServiceDescriptor.Singleton<IDirectiveAssistant, ClaudeDirectiveAssistant>());
    }
}
