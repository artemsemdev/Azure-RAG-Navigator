using Npgsql;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresRetrievalBackend(NpgsqlDataSource dataSource) : IRetrievalBackend, IRetrievalService
{
    private const string HybridQuery = """
        WITH keyword_query AS (
            SELECT to_tsquery('simple', string_agg(quote_literal(term), ' | ')) AS query
            FROM unnest(tsvector_to_array(to_tsvector('english', @query))) AS terms(term)
        ),
        visible AS NOT MATERIALIZED (
            SELECT * FROM chunk
            WHERE (acl_groups = '{}' OR acl_groups && @caller_groups)
              AND (cardinality(@source_ids) = 0 OR source_id = ANY(@source_ids))
              AND (cardinality(@doc_types) = 0 OR doc_type = ANY(@doc_types))
              AND (@include_superseded OR status <> 'superseded')
        ),
        vectors AS (
            SELECT chunk_id, embedding <=> @embedding::halfvec AS distance
            FROM visible
            ORDER BY embedding <=> @embedding::halfvec
            LIMIT 50
        ),
        keywords AS (
            SELECT chunk_id, ts_rank_cd(search_terms, query, 1) AS relevance
            FROM visible CROSS JOIN keyword_query
            WHERE search_terms @@ query
            ORDER BY relevance DESC, chunk_id
            LIMIT 50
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
               c.doc_type, c.status, c.document_date, c.document_owner, f.score, count(*) OVER ()::integer AS candidate_count
        FROM fused AS f JOIN chunk AS c USING (chunk_id)
        ORDER BY f.score DESC, c.chunk_id
        LIMIT @limit;
        """;

    public async Task<RetrievalPage> RetrieveAsync(RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);
        if (query.Embedding.Length != PostgresSchema.Dimensions)
            throw new ArgumentException($"Embedding must have {PostgresSchema.Dimensions} dimensions.", nameof(query));

        await using var command = dataSource.CreateCommand(HybridQuery);
        command.Parameters.AddWithValue("query", query.Text);
        command.Parameters.AddWithValue("embedding", query.Embedding.ToArray());
        command.Parameters.AddWithValue("caller_groups", query.CallerGroups.ToArray());
        command.Parameters.AddWithValue("source_ids", query.SourceIds.ToArray());
        command.Parameters.AddWithValue("doc_types", query.DocTypes.ToArray());
        command.Parameters.AddWithValue("include_superseded", query.IncludeSuperseded);
        command.Parameters.AddWithValue("limit", query.Limit);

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
                },
                Score = reader.GetDouble(11),
            });
            candidates = reader.GetInt32(12);
        }

        return new RetrievalPage(results, candidates);
    }

    public async Task<IReadOnlyList<RetrievalResult>> SearchAsync(
        string query, ReadOnlyMemory<float> queryEmbedding, int topK = 5, CancellationToken cancellationToken = default)
        => (await RetrieveAsync(new RetrievalQuery(query, queryEmbedding, topK), cancellationToken)).Results;
}
