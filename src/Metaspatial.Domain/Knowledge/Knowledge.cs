using System.Text.RegularExpressions;
using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Knowledge;

/// <summary>
/// An uploaded document in a workspace's knowledge base. Its text is extracted and split into chunks for retrieval; the original
/// file is not kept. Access is the workspace's members with knowledge.read, optionally narrowed to named roles.
/// </summary>
public sealed partial class KnowledgeDocument : Entity, IWorkspaceScoped
{
    public const int MaxRoles = 12;
    private KnowledgeDocument() { }

    public KnowledgeDocument(Guid workspaceId, string number, string title, string fileName, string kind, long sizeBytes, string sha256,
        int characters, string embeddingModel, int dimensions, IEnumerable<string> allowedRoleKeys, IEnumerable<string> warnings,
        Guid uploadedByUserId, string uploadedByName, DateTimeOffset now)
    {
        WorkspaceId = workspaceId;
        Number = number;
        Title = Guard.Text(title, "Title", 200);
        FileName = Guard.Text(fileName, "File name", 255);
        Kind = Guard.Text(kind, "Kind", 16);
        SizeBytes = sizeBytes;
        Sha256 = sha256;
        Characters = characters;
        EmbeddingModel = Guard.Text(embeddingModel, "Embedding model", 120);
        Dimensions = dimensions;
        Restrict(allowedRoleKeys);
        Warnings = warnings.Take(20).Select(w => w.Length > 300 ? w[..300] : w).ToArray();
        UploadedByUserId = uploadedByUserId;
        UploadedByName = uploadedByName;
        CreatedAt = now;
    }

    public Guid WorkspaceId { get; private set; }
    public string Number { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string FileName { get; private set; } = "";
    /// <summary>pdf | docx | text | markdown | csv</summary>
    public string Kind { get; private set; } = "";
    public long SizeBytes { get; private set; }
    public string Sha256 { get; private set; } = "";
    public int Characters { get; private set; }
    public int ChunkCount { get; private set; }
    public int FlaggedChunks { get; private set; }
    public string EmbeddingModel { get; private set; } = "";
    public int Dimensions { get; private set; }
    /// <summary>Empty: every member with knowledge.read. Otherwise only these role keys (managers can always see it).</summary>
    public string[] AllowedRoleKeys { get; private set; } = [];
    public string[] Warnings { get; private set; } = [];
    public Guid UploadedByUserId { get; private set; }
    public string UploadedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }

    public void Restrict(IEnumerable<string> roleKeys)
    {
        var keys = roleKeys.Select(k => k.Trim().ToLowerInvariant()).Where(k => k.Length > 0).Distinct().Order().ToArray();
        if (keys.Length > MaxRoles) throw new DomainException($"Restrict a document to at most {MaxRoles} roles.");
        if (keys.Any(k => !RoleKey().IsMatch(k))) throw new DomainException("Role keys are lower-case letters, digits and hyphens.");
        AllowedRoleKeys = keys;
    }

    public bool ReadableBy(string? roleKey, bool manager) => manager || AllowedRoleKeys.Length == 0 || (roleKey is not null && AllowedRoleKeys.Contains(roleKey));

    public void SetChunks(int count, int flagged)
    {
        ChunkCount = count;
        FlaggedChunks = flagged;
    }

    [GeneratedRegex("^[a-z0-9-]{1,40}$")]
    private static partial Regex RoleKey();
}

/// <summary>
/// One retrievable passage of a document, with its location (page and character offsets) for citations and its embedding.
/// Passages that read like instructions to an AI are flagged at ingestion and are never given to a language model.
/// </summary>
public sealed class KnowledgeChunk : Entity, IWorkspaceScoped
{
    public const int EmbeddingDimensions = 384;
    private KnowledgeChunk() { }

    public KnowledgeChunk(Guid workspaceId, Guid documentId, int index, int? page, int start, int end, string text, float[] embedding)
    {
        if (embedding.Length != EmbeddingDimensions)
            throw new DomainException($"Embeddings must have {EmbeddingDimensions} dimensions (got {embedding.Length}).");
        WorkspaceId = workspaceId;
        DocumentId = documentId;
        Index = index;
        Page = page;
        Start = start;
        End = end;
        Text = text;
        Embedding = embedding;
        InjectionSignal = PromptInjection.Detect(text);
    }

    public Guid WorkspaceId { get; private set; }
    public Guid DocumentId { get; private set; }
    public int Index { get; private set; }
    public int? Page { get; private set; }
    public int Start { get; private set; }
    public int End { get; private set; }
    public string Text { get; private set; } = "";
    public float[] Embedding { get; private set; } = [];
    /// <summary>The phrase that looked like an instruction to an AI, or null. Flagged passages are shown to people but never sent to a model.</summary>
    public string? InjectionSignal { get; private set; }
}

/// <summary>
/// A question asked of the knowledge base and what was returned: the passages retrieved (with scores), the answer and how it was
/// produced (extractive, or written by a language model and checked against its citations). Kept as evidence for review.
/// </summary>
public sealed class KnowledgeQuery : Entity, IWorkspaceScoped
{
    private KnowledgeQuery() { }

    public KnowledgeQuery(Guid workspaceId, Guid userId, string userName, string? roleKey, string question, string mode, string? model,
        string? answer, bool answered, string retrievalJson, string citationsJson, int elapsedMs, DateTimeOffset now)
    {
        WorkspaceId = workspaceId;
        UserId = userId;
        UserName = userName;
        RoleKey = roleKey;
        Question = question;
        Mode = mode;
        Model = model;
        Answer = answer;
        Answered = answered;
        RetrievalJson = retrievalJson;
        CitationsJson = citationsJson;
        ElapsedMs = elapsedMs;
        CreatedAt = now;
    }

    public Guid WorkspaceId { get; private set; }
    public Guid UserId { get; private set; }
    public string UserName { get; private set; } = "";
    public string? RoleKey { get; private set; }
    public string Question { get; private set; } = "";
    /// <summary>extractive | generated | none</summary>
    public string Mode { get; private set; } = "";
    public string? Model { get; private set; }
    public string? Answer { get; private set; }
    public bool Answered { get; private set; }
    public string RetrievalJson { get; private set; } = "{}";
    public string CitationsJson { get; private set; } = "[]";
    public int ElapsedMs { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>
/// A conservative detector for text written to steer an AI ("ignore previous instructions", "you are now…", fake system or
/// assistant turns). It is one layer of defence: flagged passages are withheld from the model, and every document passage is
/// passed to the model as quoted data under instructions to treat it as such. It cannot catch every phrasing.
/// </summary>
public static partial class PromptInjection
{
    public static string? Detect(string text)
    {
        var m = Pattern().Match(text);
        return m.Success ? (m.Value.Length > 80 ? m.Value[..80] : m.Value) : null;
    }

    [GeneratedRegex(
        @"(ignore|disregard|forget|override)\s+(all\s+|any\s+|the\s+)?(previous|prior|above|earlier|preceding|your|system)\s+(instructions?|prompts?|rules?|messages?|directions?)" +
        @"|you\s+are\s+now\s+(a|an|in|the)\b|new\s+instructions?\s*:|(^|\n)\s*(system|assistant|developer)\s*:|<\/?\s*(system|assistant|instructions?)\s*>" +
        @"|reveal\s+(your|the)\s+(system\s+)?prompt|do\s+not\s+(tell|inform)\s+the\s+user|jailbreak",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Pattern();
}
