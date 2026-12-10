namespace Metaspatial.Application.Knowledge;

/// <summary>
/// Search over stored chunks. Implemented in infrastructure with PostgreSQL: full-text search (a generated tsvector with a GIN
/// index) and cosine similarity through pgvector when the extension is installed, or an exact scan in the application otherwise.
/// Both searches are restricted to the given workspace and documents, so access control is applied before ranking.
/// </summary>
public interface IKnowledgeIndex
{
    /// <summary>"pgvector" or "exact-scan".</summary>
    Task<string> VectorBackendAsync(CancellationToken ct);
    Task<IReadOnlyList<RankedChunk>> LexicalAsync(Guid workspaceId, IReadOnlyCollection<Guid> documentIds, string query, int limit, CancellationToken ct);
    Task<IReadOnlyList<RankedChunk>> SemanticAsync(Guid workspaceId, IReadOnlyCollection<Guid> documentIds, float[] query, int limit, CancellationToken ct);
}

public sealed record RankedChunk(Guid ChunkId, double Score);

/// <summary>A passage given to the language model, numbered as it will be cited.</summary>
public sealed record CopilotPassage(int Number, string Source, string Text);

/// <summary>The model's raw answer, before validation: whether the passages answer the question, the text with [n] markers, and the numbers it says it used.</summary>
public sealed record CopilotDraft(bool Answerable, string Answer, IReadOnlyList<int> Cited);

/// <summary>
/// Optional: writes an answer from retrieved passages (Claude, when credentials are configured). It receives only the question and
/// the passages and has no tools, so it cannot read or change anything else. Without it the copilot answers extractively.
/// </summary>
public interface ICopilotWriter
{
    bool IsEnabled { get; }
    string? Model { get; }
    Task<CopilotDraft> WriteAsync(string question, IReadOnlyList<CopilotPassage> passages, CancellationToken ct);
}

public sealed class CopilotUnavailableException(string reason, Exception? inner = null) : Exception(reason, inner);

public sealed class DisabledCopilotWriter : ICopilotWriter
{
    public bool IsEnabled => false;
    public string? Model => null;
    public Task<CopilotDraft> WriteAsync(string question, IReadOnlyList<CopilotPassage> passages, CancellationToken ct) =>
        throw new CopilotUnavailableException("No language model is configured.");
}
