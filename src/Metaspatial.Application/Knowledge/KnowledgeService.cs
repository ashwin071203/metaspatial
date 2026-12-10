using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Application.Intelligence;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Knowledge;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Knowledge;

/// <summary>
/// The document copilot. Upload: text is extracted, chunked and embedded by the internal ML service, and stored per workspace.
/// Ask: hybrid retrieval over the documents the user may read (full-text and vector rankings fused by reciprocal rank, then
/// re-ordered by a cross-encoder), then either a model-written answer whose every citation is checked, or the passages themselves.
/// Nothing here changes operational data.
/// </summary>
public sealed partial class KnowledgeService(IAppDbContext db, ITenantContext tenant, IAuditLog audit, WorkspaceClock clock, IMlService ml,
    IKnowledgeIndex index, ICopilotWriter writer)
{
    public const long MaxUploadBytes = 10 * 1024 * 1024;
    public const int MaxDocumentsPerWorkspace = 500;
    private const int CandidatesPerSearch = 40;
    private const int RrfK = 60;
    private const int RerankCandidates = 20;
    private const int MaxCitations = 6;
    /// <summary>Cross-encoder logit below which a passage is treated as not relevant (ms-marco-MiniLM scores relevant passages well above 0).</summary>
    public const double RerankFloor = -2.0;
    /// <summary>Cosine similarity a vector-only match must reach when no reranker score is available.</summary>
    public const double SimilarityFloor = 0.6;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private bool Manager => tenant.HasPermission(Permissions.KnowledgeManage);

    /// <summary>Documents this user may read: all for managers; otherwise unrestricted ones and those shared with their role.</summary>
    private IQueryable<KnowledgeDocument> Readable()
    {
        if (Manager) return db.KnowledgeDocuments;
        var role = tenant.RoleKey;
        return db.KnowledgeDocuments.Where(d => d.AllowedRoleKeys.Length == 0 || (role != null && d.AllowedRoleKeys.Contains(role)));
    }

    // ── Documents ────────────────────────────────────────────────────────────────────────────────────────

    public async Task<KnowledgeDocumentDto> UploadAsync(Stream content, string fileName, string? title, IReadOnlyList<string> roleKeys, CancellationToken ct)
    {
        var ws = tenant.RequireWorkspace();
        fileName = Path.GetFileName(fileName ?? "").Trim();
        if (fileName.Length is 0 or > 255) throw new DomainException("The file needs a name of at most 255 characters.");
        if (!ml.Enabled) throw new MlUnavailableException("Document upload needs the ML service, which is not configured (Ml:BaseUrl).");
        await CheckRolesAsync(roleKeys, ct);
        if (await db.KnowledgeDocuments.CountAsync(ct) >= MaxDocumentsPerWorkspace)
            throw new DomainException($"A workspace can hold up to {MaxDocumentsPerWorkspace} documents. Delete some first.");

        using var buffer = new MemoryStream();
        await CopyLimitedAsync(content, buffer, ct);
        var bytes = buffer.ToArray();
        if (bytes.Length == 0) throw new DomainException("The file is empty.");
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var duplicate = await db.KnowledgeDocuments.AsNoTracking().Where(d => d.Sha256 == sha).Select(d => d.Number).FirstOrDefaultAsync(ct);
        if (duplicate is not null) throw new ConflictException($"This file is already in the knowledge base as {duplicate}.");

        // The extractor gets its own stream: it may dispose it.
        MlExtraction extraction;
        using (var forExtraction = new MemoryStream(bytes, writable: false))
            extraction = await ml.ExtractAsync(forExtraction, fileName, ct);
        if (extraction.Chunks.Count == 0) throw new DomainException("No text could be extracted from the file.");
        if (extraction.Dimensions != KnowledgeChunk.EmbeddingDimensions)
            throw new DomainException($"The embedding model returned {extraction.Dimensions} dimensions; {KnowledgeChunk.EmbeddingDimensions} are required.");

        var numbers = await db.KnowledgeDocuments.Select(d => d.Number).ToListAsync(ct);
        var next = numbers.Select(n => int.TryParse(n.AsSpan(4), out var v) ? v : 0).DefaultIfEmpty(0).Max() + 1;
        var docTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(fileName) : title.Trim();
        var doc = new KnowledgeDocument(ws, $"DOC-{next:0000}", docTitle, fileName, extraction.Kind, bytes.Length, sha, extraction.Characters,
            extraction.EmbeddingModel, extraction.Dimensions, roleKeys, extraction.Warnings, tenant.UserId ?? Guid.Empty, tenant.ActorName, clock.UtcNow);
        var chunks = extraction.Chunks.Select(c => new KnowledgeChunk(ws, doc.Id, c.Index, c.Page, c.Start, c.End, c.Text, c.Embedding)).ToList();
        doc.SetChunks(chunks.Count, chunks.Count(c => c.InjectionSignal is not null));
        db.KnowledgeDocuments.Add(doc);
        db.KnowledgeChunks.AddRange(chunks);
        await Governance.GovernanceService.TouchAsync(db, $"embedding:{extraction.EmbeddingModel}", extraction.Dimensions.ToString(), "embedding", extraction.EmbeddingModel,
            "Local sentence-embedding model in the ML service (version column: dimensions).", clock.UtcNow, ct);
        audit.Record("knowledge.upload", "KnowledgeDocument", doc.Id.ToString(), AuditOutcome.Success,
            after: new { doc.Number, doc.Title, doc.FileName, doc.Kind, doc.SizeBytes, doc.Sha256, doc.ChunkCount, doc.FlaggedChunks, doc.AllowedRoleKeys });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            throw new ConflictException("Another document was added at the same moment. Please try again.");
        }
        return Dto(doc);
    }

    private static async Task CopyLimitedAsync(Stream source, Stream target, CancellationToken ct)
    {
        var buf = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buf, ct)) > 0)
        {
            total += read;
            if (total > MaxUploadBytes) throw new DomainException($"The file is larger than {MaxUploadBytes / (1024 * 1024)} MB.");
            await target.WriteAsync(buf.AsMemory(0, read), ct);
        }
    }

    private async Task CheckRolesAsync(IReadOnlyList<string> roleKeys, CancellationToken ct)
    {
        if (roleKeys.Count == 0) return;
        var orgId = await db.Workspaces.Where(w => w.Id == tenant.RequireWorkspace()).Select(w => w.OrganizationId).SingleAsync(ct);
        var known = await db.Roles.Where(r => r.OrganizationId == orgId).Select(r => r.Key).ToListAsync(ct);
        var unknown = roleKeys.Select(k => k.Trim().ToLowerInvariant()).Where(k => k.Length > 0 && !known.Contains(k)).ToList();
        if (unknown.Count > 0) throw new DomainException($"Unknown role(s): {string.Join(", ", unknown)}.");
    }

    public async Task<IReadOnlyList<KnowledgeDocumentDto>> ListAsync(CancellationToken ct) =>
        (await Readable().AsNoTracking().OrderByDescending(d => d.CreatedAt).ToListAsync(ct)).Select(Dto).ToList();

    public async Task<KnowledgeDocumentDetailDto> GetAsync(Guid id, int? from, CancellationToken ct)
    {
        var doc = await Readable().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Document not found.");
        var start = Math.Max(0, from ?? 0);
        var passages = await db.KnowledgeChunks.AsNoTracking().Where(c => c.DocumentId == id && c.Index >= start).OrderBy(c => c.Index).Take(50)
            .Select(c => new KnowledgePassageDto(c.Index, c.Page, c.Start, c.End, c.Text, c.InjectionSignal)).ToListAsync(ct);
        return new KnowledgeDocumentDetailDto(Dto(doc), passages, doc.ChunkCount);
    }

    public async Task<KnowledgeDocumentDto> RestrictAsync(Guid id, RestrictDocumentRequest req, CancellationToken ct)
    {
        var doc = await db.KnowledgeDocuments.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Document not found.");
        await CheckRolesAsync(req.RoleKeys, ct);
        var before = doc.AllowedRoleKeys;
        doc.Restrict(req.RoleKeys);
        audit.Record("knowledge.restrict", "KnowledgeDocument", doc.Id.ToString(), AuditOutcome.Success,
            before: new { roles = before }, after: new { roles = doc.AllowedRoleKeys });
        await db.SaveChangesAsync(ct);
        return Dto(doc);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.KnowledgeDocuments.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Document not found.");
        db.KnowledgeDocuments.Remove(doc); // chunks are removed by the database (cascade)
        audit.Record("knowledge.delete", "KnowledgeDocument", doc.Id.ToString(), AuditOutcome.Success,
            before: new { doc.Number, doc.Title, doc.FileName, doc.Sha256 });
        await db.SaveChangesAsync(ct);
    }

    private static KnowledgeDocumentDto Dto(KnowledgeDocument d) => new(d.Id, d.Number, d.Title, d.FileName, d.Kind, d.SizeBytes, d.Characters, d.ChunkCount,
        d.FlaggedChunks, d.AllowedRoleKeys, d.Warnings, d.EmbeddingModel, d.UploadedByName, d.CreatedAt);

    // ── Ask ──────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record Candidate(Guid ChunkId, int? LexicalRank, double? Lexical, int? SemanticRank, double? Similarity, double Fused)
    {
        public double? Rerank { get; set; }
    }

    public async Task<AskResponseDto> AskAsync(AskRequest req, CancellationToken ct)
    {
        var ws = tenant.RequireWorkspace();
        var question = (req.Question ?? "").Trim();
        if (question.Length < 3) throw new DomainException("Ask a question of at least 3 characters.");
        if (question.Length > 1000) throw new DomainException("Questions are limited to 1,000 characters.");
        var watch = Stopwatch.StartNew();
        var notes = new List<string>();

        var docs = await Readable().AsNoTracking().Select(d => new { d.Id, d.Number, d.Title }).ToDictionaryAsync(d => d.Id, ct);
        var docIds = docs.Keys.ToList();
        var backend = await index.VectorBackendAsync(ct);

        // 1. Lexical and semantic candidates, each restricted to the readable documents.
        var lexical = docIds.Count == 0 ? [] : await index.LexicalAsync(ws, docIds, question, CandidatesPerSearch, ct);
        IReadOnlyList<RankedChunk> semantic = [];
        var semanticUsed = false;
        if (docIds.Count > 0 && ml.Enabled)
        {
            try
            {
                var vector = (await ml.EmbedAsync([question], true, ct)).Single();
                semantic = await index.SemanticAsync(ws, docIds, vector, CandidatesPerSearch, ct);
                semanticUsed = true;
            }
            catch (MlUnavailableException ex) { notes.Add($"Keyword search only: {ex.Message}"); }
        }
        else if (docIds.Count > 0) notes.Add("Keyword search only: the ML service is not configured, so meaning-based search is unavailable.");

        // 2. Reciprocal rank fusion: robust to the two scores being on different scales.
        var fused = new Dictionary<Guid, Candidate>();
        for (var i = 0; i < lexical.Count; i++)
            fused[lexical[i].ChunkId] = new Candidate(lexical[i].ChunkId, i + 1, lexical[i].Score, null, null, 1.0 / (RrfK + i + 1));
        for (var i = 0; i < semantic.Count; i++)
        {
            var s = semantic[i];
            fused[s.ChunkId] = fused.TryGetValue(s.ChunkId, out var c)
                ? c with { SemanticRank = i + 1, Similarity = s.Score, Fused = c.Fused + 1.0 / (RrfK + i + 1) }
                : new Candidate(s.ChunkId, null, null, i + 1, s.Score, 1.0 / (RrfK + i + 1));
        }
        var shortlist = fused.Values.OrderByDescending(c => c.Fused).Take(RerankCandidates).ToList();
        var chunkIds = shortlist.Select(c => c.ChunkId).ToList();
        var chunks = await db.KnowledgeChunks.AsNoTracking().Where(c => chunkIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        shortlist = shortlist.Where(c => chunks.ContainsKey(c.ChunkId) && docs.ContainsKey(chunks[c.ChunkId].DocumentId)).ToList();

        // 3. Cross-encoder rerank and a relevance floor.
        var reranked = false;
        if (shortlist.Count > 0 && ml.Enabled)
        {
            try
            {
                var scores = await ml.RerankAsync(question, shortlist.Select(c => chunks[c.ChunkId].Text).ToList(), ct);
                for (var i = 0; i < shortlist.Count; i++) shortlist[i].Rerank = scores[i];
                reranked = true;
            }
            catch (MlUnavailableException ex) { notes.Add($"Not reranked: {ex.Message}"); }
        }
        var relevant = reranked
            ? shortlist.Where(c => c.Rerank >= RerankFloor).OrderByDescending(c => c.Rerank).ToList()
            : shortlist.Where(c => c.LexicalRank is not null || c.Similarity >= SimilarityFloor).ToList();
        var top = relevant.Take(MaxCitations).ToList();

        var citations = top.Select((c, i) =>
        {
            var ch = chunks[c.ChunkId];
            var d = docs[ch.DocumentId];
            return new CitationDto(i + 1, d.Id, d.Number, d.Title, ch.Index, ch.Page, ch.Start, ch.End, ch.Text, c.LexicalRank, c.Similarity is { } s ? Math.Round(s, 4) : null,
                c.Rerank is { } r ? Math.Round(r, 3) : null, false, ch.InjectionSignal is not null, ch.InjectionSignal);
        }).ToList();
        if (citations.Any(c => c.WithheldFromModel))
            notes.Add("Some passages contain text that reads like instructions to an AI; they are shown here but were not given to the language model.");

        // 4. Answer.
        string mode;
        string? answer = null;
        var answered = false;
        string? model = null;
        if (docIds.Count == 0)
        {
            mode = "none";
            notes.Add(docs.Count == 0 && !Manager ? "There are no documents you can read." : "The knowledge base is empty.");
        }
        else if (citations.Count == 0)
        {
            mode = "none";
            notes.Add("No passage in the documents you can read is relevant enough to answer this.");
        }
        else
        {
            mode = "extractive";
            answered = true;
            var forModel = citations.Where(c => !c.WithheldFromModel).ToList();
            if (writer.IsEnabled && forModel.Count > 0)
            {
                try
                {
                    var draft = await writer.WriteAsync(question,
                        forModel.Select(c => new CopilotPassage(c.Number, $"{c.DocumentNumber} {c.DocumentTitle}{(c.Page is { } p ? $", page {p}" : "")}", c.Text)).ToList(), ct);
                    var checkedAnswer = Validate(draft, forModel.Select(c => c.Number).ToHashSet());
                    model = writer.Model;
                    if (checkedAnswer.Problem is not null)
                        notes.Add($"The model's answer was discarded ({checkedAnswer.Problem}); showing the passages instead.");
                    else if (!checkedAnswer.Answerable)
                    {
                        mode = "generated";
                        answered = false;
                        answer = "The documents retrieved do not answer this question.";
                    }
                    else
                    {
                        mode = "generated";
                        answer = checkedAnswer.Text;
                        citations = citations.Select(c => c with { CitedInAnswer = checkedAnswer.Cited.Contains(c.Number) }).ToList();
                    }
                }
                catch (CopilotUnavailableException ex) { notes.Add($"No written answer: {ex.Message}. Showing the passages instead."); }
            }
            else if (!writer.IsEnabled)
                notes.Add("No language model is configured, so the answer is the most relevant passages themselves, quoted with their sources.");
            if (mode == "extractive") citations = citations.Select(c => c with { CitedInAnswer = true }).ToList();
        }

        var retrieval = $"{(semanticUsed ? $"Hybrid: full-text + vector ({backend})" : "Full-text")} over {docIds.Count} document(s), " +
                        $"fused by reciprocal rank (k={RrfK}){(reranked ? $", reranked by cross-encoder (floor {RerankFloor})" : "")}; " +
                        $"{lexical.Count} keyword and {semantic.Count} vector candidates.";
        var elapsed = (int)watch.ElapsedMilliseconds;
        var record = new KnowledgeQuery(ws, tenant.UserId ?? Guid.Empty, tenant.ActorName, tenant.RoleKey, question, mode, model, answer, answered,
            JsonSerializer.Serialize(new
            {
                retrieval, backend, documents = docIds.Count, reranked, semanticUsed,
                candidates = shortlist.Select(c => new { c.ChunkId, c.LexicalRank, c.Lexical, c.SemanticRank, c.Similarity, c.Fused, c.Rerank }),
            }, Json),
            JsonSerializer.Serialize(citations.Select(c => new { c.Number, c.DocumentId, c.DocumentNumber, c.ChunkIndex, c.Page, c.CitedInAnswer, c.WithheldFromModel }), Json),
            elapsed, clock.UtcNow);
        db.KnowledgeQueries.Add(record);
        if (model is not null)
            await Governance.GovernanceService.TouchAsync(db, $"llm:{model}", "api", "llm", model, "Optional language model that writes copilot answers from retrieved passages; every citation is checked.", clock.UtcNow, ct);
        audit.Record("knowledge.ask", "KnowledgeQuery", record.Id.ToString(), AuditOutcome.Success,
            after: new { mode, answered, citations = citations.Count, model, documents = docIds.Count });
        await db.SaveChangesAsync(ct);
        return new AskResponseDto(record.Id, question, mode, answered, answer, model, citations, retrieval, notes, docIds.Count, elapsed, record.CreatedAt);
    }

    public sealed record CheckedAnswer(bool Answerable, string Text, IReadOnlySet<int> Cited, string? Problem);

    /// <summary>
    /// Checks a model-written answer against the passages it was given: citation markers that do not refer to a given passage are
    /// a reason to discard it, and an answer that claims to answer without citing anything is discarded too.
    /// </summary>
    public static CheckedAnswer Validate(CopilotDraft draft, IReadOnlySet<int> allowed)
    {
        var text = (draft.Answer ?? "").Trim();
        if (!draft.Answerable) return new CheckedAnswer(false, "", new HashSet<int>(), null);
        if (text.Length == 0) return new CheckedAnswer(true, "", new HashSet<int>(), "it was empty");
        if (text.Length > 6000) return new CheckedAnswer(true, "", new HashSet<int>(), "it was too long");
        var markers = Marker().Matches(text).SelectMany(m => m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(s => int.TryParse(s, out var n) ? n : -1).ToList();
        if (markers.Count == 0) return new CheckedAnswer(true, "", new HashSet<int>(), "it cited no passage");
        var invalid = markers.Where(n => !allowed.Contains(n)).Distinct().ToList();
        if (invalid.Count > 0) return new CheckedAnswer(true, "", new HashSet<int>(), $"it cited passage(s) it was not given: {string.Join(", ", invalid)}");
        return new CheckedAnswer(true, text, markers.ToHashSet(), null);
    }

    [GeneratedRegex(@"\[(\d+(?:\s*,\s*\d+)*)\]")]
    private static partial Regex Marker();

    public async Task<PagedResult<KnowledgeQuerySummaryDto>> HistoryAsync(int? page, int? pageSize, CancellationToken ct)
    {
        var q = new PageQuery(page ?? 1, pageSize ?? 20);
        var mine = db.KnowledgeQueries.AsNoTracking().Where(x => x.UserId == tenant.UserId);
        var total = await mine.CountAsync(ct);
        var rows = await mine.OrderByDescending(x => x.CreatedAt).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize).ToListAsync(ct);
        return new PagedResult<KnowledgeQuerySummaryDto>(rows.Select(x => new KnowledgeQuerySummaryDto(x.Id, x.Question, x.Mode, x.Answered,
            JsonSerializer.Deserialize<List<JsonElement>>(x.CitationsJson)?.Count ?? 0, x.UserName, x.CreatedAt)).ToList(), q.SafePage, q.SafePageSize, total);
    }
}
