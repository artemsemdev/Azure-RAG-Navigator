using System.Diagnostics;
using Npgsql;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Observability;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresRetrievalBackend(NpgsqlDataSource dataSource, PostgresEmbeddingProfile profile,
    PostgresRetrievalOptions? options = null) : IRetrievalBackend, IRetrievalService
{
    private const string HybridQuery = """
        WITH keyword_query AS (
            SELECT to_tsquery('simple', string_agg(quote_literal(term), ' | ')) AS query
            FROM unnest(tsvector_to_array(to_tsvector('english', @query))) AS terms(term)
        ),
        visible AS NOT MATERIALIZED (
            SELECT * FROM chunk
            WHERE (acl_groups = '{}' OR (NOT @public_only AND acl_groups && @caller_groups))
              AND (cardinality(@source_ids) = 0 OR source_id = ANY(@source_ids))
              AND (cardinality(@doc_types) = 0 OR doc_type = ANY(@doc_types))
              AND (@include_superseded OR status <> 'superseded')
        ),
        VECTOR_CANDIDATES
        keywords AS (
            SELECT chunk_id, ts_rank_cd(indexed_terms, query, 1) AS relevance
            FROM visible CROSS JOIN keyword_query
            WHERE @use_keywords AND indexed_terms @@ query
            ORDER BY relevance DESC, chunk_id
            LIMIT @candidate_limit
        ),
        ranks AS (
            SELECT chunk_id, row_number() OVER (ORDER BY distance, chunk_id) AS rank FROM vectors
            UNION ALL
            SELECT chunk_id, row_number() OVER (ORDER BY relevance DESC, chunk_id) FROM keywords
        ),
        fused AS (
            SELECT chunk_id, sum(1.0::double precision / (60 + rank)) AS score
            FROM ranks GROUP BY chunk_id
        )
        SELECT c.chunk_id, c.source_id, c.title, c.file_name, c.section, c.chunk_index, c.content,
               c.doc_type, c.status, c.document_date, c.document_owner, f.score, count(*) OVER ()::integer AS candidate_count,
               c.superseded_by, c.last_reviewed, history.predecessors, c.section_path, c.chunking_strategy,
               k.relevance::double precision, 1.0 - v.distance
        FROM fused AS f JOIN chunk AS c USING (chunk_id)
        LEFT JOIN keywords AS k ON @with_scores AND k.chunk_id = c.chunk_id
        LEFT JOIN vectors AS v ON @with_scores AND v.chunk_id = c.chunk_id
        LEFT JOIN LATERAL (
            SELECT array_agg(item.document_reference ORDER BY item.document_reference) AS predecessors
            FROM (
                SELECT DISTINCT older.document_reference
                FROM chunk AS older
                WHERE older.superseded_by = c.document_reference AND older.source_id <> c.source_id
                  AND older.document_reference IS NOT NULL AND older.status = 'superseded'
                  AND (older.acl_groups = '{}' OR (NOT @public_only AND older.acl_groups && @caller_groups))
                ORDER BY older.document_reference LIMIT 20
            ) AS item
        ) AS history ON c.document_reference IS NOT NULL
        ORDER BY f.score * CASE WHEN @rank_lifecycle THEN
            CASE c.status WHEN 'accepted' THEN 1.10 WHEN 'deprecated' THEN 0.80 WHEN 'superseded' THEN 0.55 ELSE 1.0 END *
            CASE WHEN COALESCE(c.last_reviewed, c.document_date) BETWEEN CURRENT_DATE - 180 AND CURRENT_DATE
                 THEN 1.05 ELSE 1.0 END ELSE 1.0 END DESC, c.chunk_id
        LIMIT @limit;
        """;

    private static string BuildHybridQuery(PostgresEmbeddingProfile profile)
    {
        var dimensions = profile.Dimensions;
        var candidates = profile.UsesBinary
            ? FormattableString.Invariant($"""
                approximate AS MATERIALIZED (
                    SELECT chunk_id, embedding_full FROM visible WHERE @use_vectors
                    ORDER BY binary_quantize(embedding_full)::bit({dimensions})
                        <~> binary_quantize(@embedding::vector)::bit({dimensions})
                    LIMIT @approximate_limit
                ),
                vectors AS (
                    SELECT chunk_id, embedding_full <=> @embedding::vector AS distance
                    FROM approximate
                    ORDER BY distance, chunk_id
                    LIMIT @candidate_limit
                ),
                """)
            : FormattableString.Invariant($"""
                vectors AS (
                    SELECT chunk_id, embedding::halfvec({dimensions}) <=> @embedding::halfvec AS distance
                    FROM visible WHERE @use_vectors
                    ORDER BY embedding::halfvec({dimensions}) <=> @embedding::halfvec
                    LIMIT @candidate_limit
                ),
                """);
        return HybridQuery.Replace("VECTOR_CANDIDATES", candidates, StringComparison.Ordinal);
    }

    private readonly string _hybridQuery = BuildHybridQuery(profile);
    private readonly PostgresRetrievalOptions _options = options ?? new();

    public async Task<RetrievalPage> RetrieveAsync(RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);
        if (query.Embedding.Length != profile.Dimensions)
            throw new ArgumentException($"Embedding must have {profile.Dimensions} dimensions.", nameof(query));

        using var activity = RagTelemetry.ActivitySource.StartActivity("postgresql.retrieve", ActivityKind.Client);
        activity?.SetTag("db.system.name", "postgresql");
        activity?.SetTag("db.operation.name", "SELECT");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        await profile.EnsureActiveAsync(command, "SELECT active_profile FROM knowledge_index FOR SHARE", cancellationToken);
        command.CommandText = _hybridQuery;
        command.Parameters.AddWithValue("query", query.Text);
        command.Parameters.AddWithValue("embedding", query.Embedding.ToArray());
        command.Parameters.AddWithValue("caller_groups", query.CallerGroups.ToArray());
        command.Parameters.AddWithValue("public_only", query.PublicOnly);
        command.Parameters.AddWithValue("source_ids", query.SourceIds.ToArray());
        command.Parameters.AddWithValue("doc_types", query.DocTypes.ToArray());
        command.Parameters.AddWithValue("include_superseded", query.IncludeSuperseded);
        command.Parameters.AddWithValue("limit", query.Limit);
        command.Parameters.AddWithValue("candidate_limit", _options.CandidatePool);
        command.Parameters.AddWithValue("approximate_limit", 3 * _options.CandidatePool);
        var mode = query.Mode ?? _options.Mode;
        command.Parameters.AddWithValue("use_vectors", mode != "keyword");
        command.Parameters.AddWithValue("use_keywords", mode != "vector");
        command.Parameters.AddWithValue("rank_lifecycle", _options.RankLifecycle);
        command.Parameters.AddWithValue("with_scores", query.Mode is not null);

        var results = new List<RetrievalResult>();
        var candidates = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new RetrievalResult
            {
                Chunk = new DocumentChunk
                {
                    ChunkId = reader.GetString(0),
                    DocumentId = reader.GetString(1),
                    DocumentTitle = reader.GetString(2),
                    FileName = reader.GetString(3),
                    Section = reader.GetString(4),
                    ChunkIndex = reader.GetInt32(5),
                    Content = reader.GetString(6),
                    DocType = reader.GetString(7),
                    Status = reader.GetString(8),
                    DocumentDate = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateOnly>(9),
                    DocumentOwner = reader.IsDBNull(10) ? null : reader.GetString(10),
                    SupersededBy = reader.IsDBNull(13) ? null : reader.GetString(13),
                    LastReviewed = reader.IsDBNull(14) ? null : reader.GetFieldValue<DateOnly>(14),
                    SectionPath = reader.IsDBNull(16) ? [] : reader.GetFieldValue<string[]>(16),
                    ChunkingStrategy = reader.GetString(17),
                },
                Score = reader.GetDouble(11),
                FullTextScore = reader.IsDBNull(18) ? null : reader.GetDouble(18),
                VectorScore = reader.IsDBNull(19) ? null : reader.GetDouble(19),
                Supersedes = reader.IsDBNull(15) ? [] : reader.GetFieldValue<string[]>(15),
            });
            candidates = reader.GetInt32(12);
        }

        return new RetrievalPage(results, candidates);
    }

    public async Task<IReadOnlyList<RetrievalResult>> SearchAsync(
        string query, ReadOnlyMemory<float> queryEmbedding, int topK = 5, CancellationToken cancellationToken = default)
        => (await RetrieveAsync(new RetrievalQuery(query, queryEmbedding, topK), cancellationToken)).Results;
}
