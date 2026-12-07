using Microsoft.Extensions.Hosting;
using Npgsql;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresSearchIndex(NpgsqlDataSource dataSource) : ISearchIndexService, IDocumentChunkReader, IHostedService
{
    Task IHostedService.StartAsync(CancellationToken cancellationToken) => CreateOrUpdateIndexAsync(cancellationToken);

    Task IHostedService.StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task CreateOrUpdateIndexAsync(CancellationToken cancellationToken = default) =>
        PostgresSchema.ApplyAsync(dataSource, cancellationToken);

    public async Task UploadChunksAsync(IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count == 0)
            return;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO chunk (chunk_id, source_id, file_name, title, section, chunk_index, content,
                               doc_type, status, acl_groups, embedding)
            VALUES (@id, @source, @file, @title, @section, @position, @content,
                    @type, @status, @groups, @embedding::halfvec)
            ON CONFLICT (chunk_id) DO UPDATE SET
                source_id = excluded.source_id, file_name = excluded.file_name,
                title = excluded.title, section = excluded.section, chunk_index = excluded.chunk_index,
                content = excluded.content, doc_type = excluded.doc_type, status = excluded.status,
                acl_groups = excluded.acl_groups, embedding = excluded.embedding, last_indexed_at = now();
            """;
        foreach (var chunk in chunks)
        {
            if (chunk.Embedding is not { Length: PostgresSchema.Dimensions } embedding)
                throw new InvalidOperationException($"Chunk '{chunk.ChunkId}' requires a {PostgresSchema.Dimensions}-dimension embedding.");

            command.Parameters.Clear();
            command.Parameters.AddWithValue("id", chunk.ChunkId);
            command.Parameters.AddWithValue("source", chunk.DocumentId);
            command.Parameters.AddWithValue("file", chunk.FileName);
            command.Parameters.AddWithValue("title", chunk.DocumentTitle);
            command.Parameters.AddWithValue("section", chunk.Section);
            command.Parameters.AddWithValue("position", chunk.ChunkIndex);
            command.Parameters.AddWithValue("content", chunk.Content);
            command.Parameters.AddWithValue("type", chunk.DocType);
            command.Parameters.AddWithValue("status", chunk.Status);
            command.Parameters.AddWithValue("groups", chunk.AclGroups.ToArray());
            command.Parameters.AddWithValue("embedding", embedding.ToArray());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task DeleteAllDocumentsAsync(CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("TRUNCATE TABLE chunk");
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SourceDocument>> GetIndexedDocumentsAsync(CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT source_id, file_name, title, count(*)::integer FROM chunk
            WHERE acl_groups = '{}'
            GROUP BY source_id, file_name, title ORDER BY file_name, source_id
            """);
        var documents = new List<SourceDocument>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            documents.Add(new SourceDocument
            {
                DocumentId = reader.GetString(0),
                FileName = reader.GetString(1),
                Title = reader.GetString(2),
                ChunkCount = reader.GetInt32(3),
            });
        }

        return documents;
    }

    public async Task<IReadOnlyList<IndexedChunk>> ReadAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT chunk_id, chunk_index, section, content FROM chunk
            WHERE source_id = @source ORDER BY chunk_index, chunk_id
            """);
        command.Parameters.AddWithValue("source", sourceId);
        var chunks = new List<IndexedChunk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            chunks.Add(new IndexedChunk(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3)));

        return chunks;
    }
}
