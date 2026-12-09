using Npgsql;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresMcpKnowledgeReader(NpgsqlDataSource dataSource) : IMcpKnowledgeReader
{
    public async Task<GetChunkOutput?> FetchChunkAsync(GetChunkInput request, CancellationToken cancellationToken, IReadOnlyList<string>? callerGroups = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var command = dataSource.CreateCommand("""
            WITH target AS (
                SELECT chunk_id, source_id, section, chunk_index, parent_id, previous_chunk_id, next_chunk_id FROM chunk
                WHERE chunk_id = @id AND (acl_groups = '{}' OR acl_groups && @caller_groups)
            )
            SELECT c.chunk_id, c.source_id, c.file_name, c.title, c.section, c.doc_type, c.content,
                   c.chunk_id = t.chunk_id AS is_target, c.status, c.superseded_by, c.document_date, c.last_reviewed, c.section_path, c.parent_id, c.parent_text
            FROM chunk AS c JOIN target AS t USING (source_id)
            WHERE (c.acl_groups = '{}' OR c.acl_groups && @caller_groups) AND
                (c.chunk_id = t.chunk_id OR
                 (@expand = 'parent' AND t.parent_id IS NULL AND c.section = t.section) OR
                 (@expand = 'neighbors' AND
                  CASE WHEN t.parent_id IS NULL THEN c.chunk_index BETWEEN t.chunk_index - 1 AND t.chunk_index + 1
                       ELSE c.chunk_id IN (t.previous_chunk_id, t.next_chunk_id) END))
            ORDER BY is_target DESC, c.chunk_index, c.chunk_id LIMIT 11
            """);
        command.Parameters.AddWithValue("caller_groups", callerGroups?.ToArray() ?? Array.Empty<string>());
        command.Parameters.AddWithValue("id", request.ChunkId);
        command.Parameters.AddWithValue("expand", request.Expand ?? "none");

        ChunkHit? primary = null;
        var expanded = new List<ChunkHit>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var title = reader.GetString(3);
            var section = reader.GetString(4);
            var hit = new ChunkHit(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(12) ? RetrievalContractMapping.GetSectionPath(title, section) : reader.GetFieldValue<string[]>(12),
                RetrievalContractMapping.DocTypeForContract(reader.GetString(5)), reader.GetString(6),
                Score: 0, Title: title, Status: reader.GetString(8),
                SupersededBy: reader.IsDBNull(9) ? null : reader.GetString(9),
                DocumentDate: reader.IsDBNull(10) ? null : reader.GetFieldValue<DateOnly>(10),
                LastReviewed: reader.IsDBNull(11) ? null : reader.GetFieldValue<DateOnly>(11));
            if (reader.GetBoolean(7))
            {
                primary = hit;
                if (request.Expand == "parent" && !reader.IsDBNull(13) && !reader.IsDBNull(14))
                    expanded.Add(hit with { ChunkId = reader.GetString(13), Content = reader.GetString(14) });
            }
            else
                expanded.Add(hit);
        }

        return primary is null ? null : new GetChunkOutput(primary, expanded);
    }

    public async Task<ListDocumentsOutput> ListDocumentsAsync(
        IReadOnlyList<string> docTypes, int limit, string afterSourceId, CancellationToken cancellationToken, string? query = null, IReadOnlyList<string>? callerGroups = null)
    {
        ArgumentNullException.ThrowIfNull(docTypes);
        await using var command = dataSource.CreateCommand("""
            SELECT source_id, min(file_name), min(title), min(doc_type), min(status),
                   count(*)::integer, max(last_indexed_at)
            FROM chunk
            WHERE (acl_groups = '{}' OR acl_groups && @caller_groups) AND source_id > @after
              AND (cardinality(@doc_types) = 0 OR doc_type = ANY(@doc_types))
              AND (@query = '' OR strpos(lower(title), lower(@query)) > 0 OR strpos(lower(file_name), lower(@query)) > 0)
            GROUP BY source_id ORDER BY source_id LIMIT @limit
            """);
        command.Parameters.AddWithValue("caller_groups", callerGroups?.ToArray() ?? Array.Empty<string>());
        command.Parameters.AddWithValue("doc_types", docTypes.ToArray());
        command.Parameters.AddWithValue("after", afterSourceId);
        command.Parameters.AddWithValue("query", query ?? string.Empty);
        command.Parameters.AddWithValue("limit", limit + 1);
        var documents = new List<KnowledgeDocument>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            documents.Add(new KnowledgeDocument(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                RetrievalContractMapping.DocTypeForContract(reader.GetString(3)),
                RetrievalContractMapping.StatusForDocumentList(reader.GetString(4)), reader.GetInt32(5), reader.GetDateTime(6)));
        }

        var cursor = documents.Count <= limit ? null : documents[limit - 1].SourceId;
        if (cursor is not null)
            documents.RemoveAt(limit);

        return new ListDocumentsOutput(documents, cursor);
    }
}
