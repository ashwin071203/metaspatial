using Metaspatial.Application.Knowledge;

namespace Metaspatial.Tests.Api;

/// <summary>
/// Test double for the optional language model behind the copilot. Off by default (the copilot then answers extractively, as it
/// does without an API key). When on, it returns <see cref="Next"/> and records the passages it was given.
/// </summary>
public sealed class ScriptedCopilotWriter : ICopilotWriter
{
    public bool IsEnabled { get; set; }
    public string? Model => IsEnabled ? "scripted-writer" : null;
    public Func<IReadOnlyList<CopilotPassage>, CopilotDraft>? Next { get; set; }
    public List<IReadOnlyList<CopilotPassage>> Calls { get; } = [];

    public Task<CopilotDraft> WriteAsync(string question, IReadOnlyList<CopilotPassage> passages, CancellationToken ct)
    {
        lock (Calls) Calls.Add(passages);
        if (Next is null) throw new CopilotUnavailableException("no scripted answer");
        return Task.FromResult(Next(passages));
    }
}
