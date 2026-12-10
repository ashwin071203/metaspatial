namespace Metaspatial.Contracts.Knowledge;

public sealed record KnowledgeDocumentDto(Guid Id, string Number, string Title, string FileName, string Kind, long SizeBytes, int Characters,
    int ChunkCount, int FlaggedChunks, IReadOnlyList<string> AllowedRoleKeys, IReadOnlyList<string> Warnings, string EmbeddingModel,
    string UploadedBy, DateTimeOffset CreatedAt);

public sealed record KnowledgePassageDto(int Index, int? Page, int Start, int End, string Text, string? InjectionSignal);

public sealed record KnowledgeDocumentDetailDto(KnowledgeDocumentDto Document, IReadOnlyList<KnowledgePassageDto> Passages, int PassagesTotal);

public sealed record RestrictDocumentRequest(IReadOnlyList<string> RoleKeys);

public sealed record AskRequest(string Question);

/// <summary>A retrieved passage. Number is the [n] used in the answer; scores are shown so a reader can judge the retrieval.</summary>
public sealed record CitationDto(int Number, Guid DocumentId, string DocumentNumber, string DocumentTitle, int ChunkIndex, int? Page, int Start, int End,
    string Text, double? LexicalRank, double? SemanticSimilarity, double? RerankScore, bool CitedInAnswer, bool WithheldFromModel, string? InjectionSignal);

/// <summary>
/// Mode: "generated" (a language model wrote the answer from the passages; every [n] was checked against them), "extractive" (no
/// model configured or available: the passages themselves are the answer) or "none" (nothing relevant was found).
/// </summary>
public sealed record AskResponseDto(Guid Id, string Question, string Mode, bool Answered, string? Answer, string? Model, IReadOnlyList<CitationDto> Citations,
    string Retrieval, IReadOnlyList<string> Notes, int DocumentsSearched, int ElapsedMs, DateTimeOffset CreatedAt);

public sealed record KnowledgeQuerySummaryDto(Guid Id, string Question, string Mode, bool Answered, int Citations, string AskedBy, DateTimeOffset CreatedAt);
