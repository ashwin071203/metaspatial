using Metaspatial.Application.Directives;

namespace Metaspatial.Tests.Api;

/// <summary>Stands in for Claude in API tests: no network, no key, and each test decides what the "model" answers.</summary>
public sealed class FakeDirectiveAssistant : IDirectiveAssistant
{
    public bool Enabled { get; set; }
    public bool IsEnabled => Enabled;
    public string? Model => Enabled ? "fake-model" : null;
    public Func<AssistantRequest, AssistantDraft>? Respond { get; set; }
    public int Calls { get; private set; }
    public AssistantRequest? LastRequest { get; private set; }

    public Task<AssistantDraft> ReadAsync(AssistantRequest request, CancellationToken ct)
    {
        Calls++;
        LastRequest = request;
        return Task.FromResult((Respond ?? throw new AssistantUnavailableException("no fake response configured"))(request));
    }

    public void Reset(bool enabled = true)
    {
        Enabled = enabled;
        Respond = null;
        Calls = 0;
        LastRequest = null;
    }

    public static AssistantDraft Draft(string? intent, string[]? sites = null, string[]? categories = null, string[]? skus = null,
        int? horizon = 7, decimal? budget = null, decimal? surge = null, bool urgent = false, AssistantEvidence[]? evidence = null,
        string[]? assumptions = null, bool actionable = true, string? problem = null) =>
        new(actionable, intent, sites ?? [], categories ?? [], skus ?? [], horizon, budget, surge, urgent, evidence ?? [], assumptions ?? [], problem);
}
