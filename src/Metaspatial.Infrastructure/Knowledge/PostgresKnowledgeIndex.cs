using System.Data;
using System.Data.Common;
using Metaspatial.Application.Knowledge;
using Metaspatial.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Metaspatial.Infrastructure.Knowledge;

/// <summary>
/// Knowledge search in PostgreSQL. Every query is bound to the workspace and to the documents the caller may read, passed in by
/// the application, so restricted passages never enter a ranking.
/// <list type="bullet">
/// <item>Full-text: the question's terms are OR-ed (a question rarely repeats every word of its answer) and ranked by ts_rank_cd
/// over a generated, GIN-indexed tsvector (English stemming and stop words).</item>
/// <item>Vectors: cosine distance computed by pgvector when the extension is installed (exact, no approximate index), or an exact
/// scan in the application that keeps only the best matches in memory.</item>
/// </list>
/// </summary>
public sealed class PostgresKnowledgeIndex(AppDbContext db) : IKnowledgeIndex
{
    private bool? _pgvector;

    /// <summary>Set to false to use the exact in-application scan even when pgvector is installed (diagnostics and tests).</summary>
    public bool? UsePgvector { get; set; }

    public async Task<string> VectorBackendAsync(CancellationToken ct) => await HasPgvectorAsync(ct) ? "pgvector" : "exact-scan";

    private async Task<bool> HasPgvectorAsync(CancellationToken ct)
    {
        if (UsePgvector is { } forced && !forced) return false;
        if (_pgvector is { } known) return known;
        await using var cmd = await CommandAsync("SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'vector')", ct);
        _pgvector = (bool)(await cmd.ExecuteScalarAsync(ct))!;
        return _pgvector.Value;
    }

    public async Task<IReadOnlyList<RankedChunk>> LexicalAsync(Guid workspaceId, IReadOnlyCollection<Guid> documentIds, string query, int limit, CancellationToken ct)
    {
        const string sql = """
            WITH q AS (
                SELECT CASE WHEN numnode(p) = 0 THEN NULL ELSE replace(p::text, ' & ', ' | ')::tsquery END AS query
                FROM plainto_tsquery('english', @q) AS p)
            SELECT c.id, ts_rank_cd(c.search_vector, q.query, 32)::float8
            FROM knowledge.chunks c, q
            WHERE q.query IS NOT NULL AND c.workspace_id = @ws AND c.document_id = ANY(@docs) AND c.search_vector @@ q.query
            ORDER BY 2 DESC, c.id
            LIMIT @k
            """;
        await using var cmd = await CommandAsync(sql, ct);
        cmd.Parameters.Add(new NpgsqlParameter("q", query));
        cmd.Parameters.Add(new NpgsqlParameter("ws", workspaceId));
        cmd.Parameters.Add(new NpgsqlParameter("docs", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = documentIds.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("k", limit));
        return await ReadAsync(cmd, ct);
    }

    public async Task<IReadOnlyList<RankedChunk>> SemanticAsync(Guid workspaceId, IReadOnlyCollection<Guid> documentIds, float[] query, int limit, CancellationToken ct)
    {
        if (await HasPgvectorAsync(ct))
        {
            const string sql = """
                SELECT c.id, (1 - (c.embedding::vector <=> @v::vector))::float8 AS similarity
                FROM knowledge.chunks c
                WHERE c.workspace_id = @ws AND c.document_id = ANY(@docs)
                ORDER BY c.embedding::vector <=> @v::vector, c.id
                LIMIT @k
                """;
            await using var cmd = await CommandAsync(sql, ct);
            cmd.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Array | NpgsqlDbType.Real) { Value = query });
            cmd.Parameters.Add(new NpgsqlParameter("ws", workspaceId));
            cmd.Parameters.Add(new NpgsqlParameter("docs", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = documentIds.ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter("k", limit));
            return await ReadAsync(cmd, ct);
        }

        // Exact scan without pgvector: stream the embeddings and keep the best `limit` (a bounded min-heap).
        var heap = new PriorityQueue<RankedChunk, double>();
        var ids = documentIds.ToList();
        await foreach (var row in db.KnowledgeChunks.AsNoTracking().IgnoreQueryFilters().Where(c => c.WorkspaceId == workspaceId && ids.Contains(c.DocumentId))
                           .Select(c => new { c.Id, c.Embedding }).AsAsyncEnumerable().WithCancellation(ct))
        {
            var s = Cosine(query, row.Embedding);
            if (heap.Count < limit) heap.Enqueue(new RankedChunk(row.Id, s), s);
            else if (s > heap.Peek().Score) { heap.Dequeue(); heap.Enqueue(new RankedChunk(row.Id, s), s); }
        }
        var list = new List<RankedChunk>(heap.Count);
        while (heap.Count > 0) list.Add(heap.Dequeue());
        list.Reverse();
        return list;
    }

    /// <summary>Cosine similarity; the embeddings are already unit length, but this does not rely on it.</summary>
    public static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    private async Task<DbCommand> CommandAsync(string sql, CancellationToken ct)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        return cmd;
    }

    private static async Task<IReadOnlyList<RankedChunk>> ReadAsync(DbCommand cmd, CancellationToken ct)
    {
        var rows = new List<RankedChunk>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(new RankedChunk(reader.GetGuid(0), reader.GetDouble(1)));
        return rows;
    }
}
