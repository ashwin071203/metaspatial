namespace Metaspatial.Api.Security;

/// <summary>
/// Configuration that must not reach a production deployment. In Production every problem found stops start-up with one
/// message listing them all, so a misconfigured server never serves real data; elsewhere they are logged as warnings.
/// </summary>
public static class StartupChecks
{
    /// <summary>Placeholder values from .env.example and the docs; a server using one is not configured yet.</summary>
    private static readonly string[] Placeholders = ["change-me", "changeme", "password", "postgres", "metaspatial"];

    public static IReadOnlyList<string> Problems(IConfiguration config, IHostEnvironment env)
    {
        var problems = new List<string>();
        var production = env.IsProduction();

        // A public showcase (Demo:OneClick) is a deliberate choice to host the fictional demo company next to real ones; it is
        // isolated by organization and locked against changes that would break it. Anything else is a demo seed left on by mistake.
        if (production && config.GetValue("Seed:Demo", false) && !config.GetValue("Demo:OneClick", false))
            problems.Add("Seed:Demo is on. Demo companies are fictional and must not be mixed with real records by accident; turn DEMO_SEED off, " +
                         "run demos with ASPNETCORE_ENVIRONMENT=Staging, or set Demo__OneClick=true for a deliberate public showcase.");

        var connection = config.GetConnectionString("Metaspatial") ?? "";
        var password = connection.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals("Password", StringComparison.OrdinalIgnoreCase))
            .Select(p => p[1].Trim()).FirstOrDefault();
        if (production && password is not null && (password.Length < 12 || Placeholders.Any(x => password.Contains(x, StringComparison.OrdinalIgnoreCase))))
            problems.Add("The database password is a placeholder or shorter than 12 characters. Set a strong POSTGRES_PASSWORD.");

        if (production && string.IsNullOrWhiteSpace(config["DataProtection:KeysPath"]))
            problems.Add("DataProtection:KeysPath is not set: session keys would be lost on every restart. Point it at a persistent volume.");

        if (production && !config.GetValue("Setup:RequireCode", true))
            problems.Add("Setup:RequireCode is off: whoever opens an empty installation first could claim it. Remove the setting.");

        var setupCode = config["Setup:Code"];
        if (!string.IsNullOrWhiteSpace(setupCode) && setupCode.Trim().Length < 12)
            problems.Add("Setup:Code is shorter than 12 characters. Use a long random code, or leave it empty to have one generated.");

        if (production && config["ANTHROPIC_API_KEY"] is { Length: > 0 } key && !key.StartsWith("sk-ant-", StringComparison.Ordinal))
            problems.Add("ANTHROPIC_API_KEY does not look like an Anthropic API key. Leave it empty to use the built-in directive reader.");

        if (!string.IsNullOrWhiteSpace(config["Ml:BaseUrl"]) && (config["Ml:InternalToken"] ?? "").Trim().Length < 24)
            problems.Add("Ml:BaseUrl is set but Ml:InternalToken is missing or shorter than 24 characters. Set ML_INTERNAL_TOKEN to the same long random value for the API and the ML service.");

        return problems;
    }

    /// <summary>Throws in Production when anything is wrong; logs warnings otherwise.</summary>
    public static void Enforce(IConfiguration config, IHostEnvironment env, ILogger log)
    {
        var problems = Problems(config, env);
        if (problems.Count == 0) return;
        if (env.IsProduction())
            throw new InvalidOperationException("METASPATIAL will not start with this production configuration:\n- " + string.Join("\n- ", problems));
        foreach (var p in problems) log.LogWarning("Configuration: {Problem}", p);
    }
}
