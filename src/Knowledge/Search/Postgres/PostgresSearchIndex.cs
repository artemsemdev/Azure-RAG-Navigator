using Microsoft.Extensions.Hosting;
using Npgsql;
using NpgsqlTypes;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresSearchIndex(NpgsqlDataSource dataSource, PostgresEmbeddingProfile profile, bool ownsIngestion) : ISearchIndexService, IIncrementalSearchIndex, IDocumentChunkReader, IHostedService
{
    Task IHostedService.StartAsync(CancellationToken cancellationToken) => CreateOrUpdateIndexAsync(cancellationToken);

    Task IHostedService.StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task CreateOrUpdateIndexAsync(CancellationToken cancellationToken = default)
    {
        if (ownsIngestion)
        {
            await PostgresSchema.ApplyAsync(dataSource, cancellationToken);
            await AdoptProfileWhileEmptyAsync(cancellationToken);
        }

        await using var command = dataSource.CreateCommand(string.Empty);
        await profile.EnsureActiveAsync(command, "SELECT active_profile FROM knowledge_index", cancellationToken);
    }

    // A new database starts with the default profile. While the index holds no
    // documents and no previous version, there is nothing to rebuild, so the
    // ingestion host publishes an empty version with its configured profile.
    // Once content exists, a profile change still needs an explicit rebuild.
    private async Task AdoptProfileWhileEmptyAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // Lock the catalog row before touching the views: publishing replaces them,
        // so a concurrent caller must not hold a view lock while it waits here.
        command.CommandText = "SELECT active_profile FROM knowledge_index FOR UPDATE";
        if (await command.ExecuteScalarAsync(cancellationToken) is string active && active == profile.Id)
            return;

        command.CommandText = """
            SELECT previous_version IS NULL AND NOT EXISTS (SELECT 1 FROM chunk)
                AND NOT EXISTS (SELECT 1 FROM knowledge_document)
            FROM knowledge_index
            """;
        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
            return;

        command.CommandText = "SELECT prepare_knowledge_index()";
        var revision = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        command.CommandText = "SELECT publish_knowledge_index(@revision, @profile, @dimensions, @binary)";
        command.Parameters.AddWithValue("revision", revision);
        command.Parameters.AddWithValue("profile", profile.Id);
        command.Parameters.AddWithValue("dimensions", profile.Dimensions);
        command.Parameters.AddWithValue("binary", profile.UsesBinary);
        await command.ExecuteScalarAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task UploadChunksAsync(IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count == 0)
            return;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        await LockRevisionAsync(command, cancellationToken);
        await UploadAsync(command, chunks, cancellationToken);
        command.Parameters.Clear();
        command.CommandText = "DELETE FROM knowledge_document WHERE source_id = ANY(@sources)";
        command.Parameters.AddWithValue("sources", chunks.Select(chunk => chunk.DocumentId).Distinct(StringComparer.Ordinal).ToArray());
        await command.ExecuteNonQueryAsync(cancellationToken);
        await AdvanceRevisionAsync(command, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal async Task UploadAsync(NpgsqlCommand command, IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken)
    {
        command.CommandText = """
            INSERT INTO chunk (chunk_id, source_id, file_name, title, section, chunk_index, content,
                               doc_type, status, document_date, document_owner, document_reference, superseded_by, last_reviewed, acl_groups, embedding,
                               indexed_text, section_path, parent_id, parent_text, previous_chunk_id, next_chunk_id, chunking_strategy, contextual_text, embedding_full)
            VALUES (@id, @source, @file, @title, @section, @position, @content,
                    @type, @status, @date, @owner, @reference, @successor, @reviewed, @groups, @embedding::halfvec,
                    @indexed_text, @section_path, @parent_id, @parent_text, @previous, @next, @strategy, @context, @embedding_full::vector)
            ON CONFLICT (chunk_id) DO UPDATE SET
                source_id = excluded.source_id, file_name = excluded.file_name,
                title = excluded.title, section = excluded.section, chunk_index = excluded.chunk_index,
                content = excluded.content, doc_type = excluded.doc_type, status = excluded.status,
                document_date = excluded.document_date, document_owner = excluded.document_owner,
                document_reference = excluded.document_reference, superseded_by = excluded.superseded_by,
                last_reviewed = excluded.last_reviewed,
                indexed_text = excluded.indexed_text, section_path = excluded.section_path,
                parent_id = excluded.parent_id, parent_text = excluded.parent_text,
                previous_chunk_id = excluded.previous_chunk_id, next_chunk_id = excluded.next_chunk_id,
                chunking_strategy = excluded.chunking_strategy, contextual_text = excluded.contextual_text,
                acl_groups = excluded.acl_groups, embedding = excluded.embedding,
                embedding_full = excluded.embedding_full, last_indexed_at = now();
            """;
        foreach (var chunk in chunks)
        {
            if (chunk.Embedding is not { } embedding || embedding.Length != profile.Dimensions)
                throw new InvalidOperationException($"Chunk '{chunk.ChunkId}' requires a {profile.Dimensions}-dimension embedding.");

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
            command.Parameters.AddWithValue("date", NpgsqlDbType.Date, (object?)chunk.DocumentDate ?? DBNull.Value);
            command.Parameters.AddWithValue("owner", NpgsqlDbType.Text, (object?)chunk.DocumentOwner ?? DBNull.Value);
            command.Parameters.AddWithValue("reference", NpgsqlDbType.Text, (object?)chunk.DocumentReference ?? DBNull.Value);
            command.Parameters.AddWithValue("successor", NpgsqlDbType.Text, (object?)chunk.SupersededBy ?? DBNull.Value);
            command.Parameters.AddWithValue("reviewed", NpgsqlDbType.Date, (object?)chunk.LastReviewed ?? DBNull.Value);
            command.Parameters.AddWithValue("indexed_text", NpgsqlDbType.Text, chunk.GetIndexText());
            command.Parameters.AddWithValue("section_path", chunk.SectionPath.ToArray());
            command.Parameters.AddWithValue("parent_id", NpgsqlDbType.Text, (object?)chunk.ParentId ?? DBNull.Value);
            command.Parameters.AddWithValue("parent_text", NpgsqlDbType.Text, (object?)chunk.ParentText ?? DBNull.Value);
            command.Parameters.AddWithValue("previous", NpgsqlDbType.Text, (object?)chunk.PreviousChunkId ?? DBNull.Value);
            command.Parameters.AddWithValue("next", NpgsqlDbType.Text, (object?)chunk.NextChunkId ?? DBNull.Value);
            command.Parameters.AddWithValue("strategy", chunk.ChunkingStrategy);
            command.Parameters.AddWithValue("context", NpgsqlDbType.Text, (object?)chunk.ContextualText ?? DBNull.Value);
            command.Parameters.AddWithValue("groups", chunk.AclGroups.ToArray());
            var coordinates = embedding.ToArray();
            command.Parameters.AddWithValue("embedding", coordinates);
            command.Parameters.AddWithValue("embedding_full", NpgsqlDbType.Array | NpgsqlDbType.Real,
                profile.UsesBinary ? coordinates : DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task DeleteAllDocumentsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        await LockRevisionAsync(command, cancellationToken);
        command.CommandText = "DELETE FROM chunk; DELETE FROM knowledge_document;";
        await command.ExecuteNonQueryAsync(cancellationToken);
        await AdvanceRevisionAsync(command, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IndexManifest> ReadManifestAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT i.revision, d.source_id, d.content_hash
            FROM knowledge_index AS i LEFT JOIN knowledge_document AS d ON true
            """);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        long revision = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            revision = reader.GetInt64(0);
            if (!reader.IsDBNull(1))
                hashes.Add(reader.GetString(1), reader.GetString(2));
        }

        return new IndexManifest(revision, hashes);
    }

    public async Task ApplyAsync(long revision, IReadOnlyList<IndexedDocumentUpdate> changes,
        IReadOnlyCollection<string>? activeSources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        if (await LockRevisionAsync(command, cancellationToken) != revision)
            throw new InvalidOperationException("The index changed during ingestion. Retry against the active index.");

        foreach (var document in changes)
        {
            command.Parameters.Clear();
            command.CommandText = "DELETE FROM chunk WHERE source_id = @source";
            command.Parameters.AddWithValue("source", document.SourceId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            await UploadAsync(command, document.Chunks, cancellationToken);

            command.Parameters.Clear();
            command.CommandText = """
                INSERT INTO knowledge_document (source_id, content_hash) VALUES (@source, @hash)
                ON CONFLICT (source_id) DO UPDATE SET content_hash = excluded.content_hash;
                """;
            command.Parameters.AddWithValue("source", document.SourceId);
            command.Parameters.AddWithValue("hash", document.ContentHash);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var removed = 0;
        if (activeSources is not null)
        {
            command.Parameters.Clear();
            command.CommandText = """
                DELETE FROM chunk WHERE NOT (source_id = ANY(@active));
                DELETE FROM knowledge_document WHERE NOT (source_id = ANY(@active));
                """;
            command.Parameters.AddWithValue("active", activeSources.ToArray());
            removed = await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (changes.Count > 0 || removed > 0)
            await AdvanceRevisionAsync(command, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<long> LockRevisionAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await profile.EnsureActiveAsync(command, "SELECT active_profile FROM knowledge_index FOR UPDATE", cancellationToken);
        command.CommandText = "SELECT revision FROM knowledge_index";
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task AdvanceRevisionAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        command.Parameters.Clear();
        command.CommandText = "UPDATE knowledge_index SET revision = revision + 1";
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

    public Task<IReadOnlyList<IndexedChunk>> ReadAsync(string sourceId, CancellationToken cancellationToken = default) =>
        ReadCoreAsync(sourceId, publicOnly: false, cancellationToken);

    public Task<IReadOnlyList<IndexedChunk>> ReadVisibleAsync(string sourceId, IReadOnlyList<string> callerGroups, CancellationToken cancellationToken = default) =>
        ReadCoreAsync(sourceId, publicOnly: true, cancellationToken, callerGroups);

    private async Task<IReadOnlyList<IndexedChunk>> ReadCoreAsync(string sourceId, bool publicOnly, CancellationToken cancellationToken, IReadOnlyList<string>? callerGroups = null)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT chunk_id, chunk_index, section, content FROM chunk
            WHERE source_id = @source AND (NOT @public_only OR acl_groups = '{}' OR acl_groups && @caller_groups) ORDER BY chunk_index, chunk_id
            """);
        command.Parameters.AddWithValue("source", sourceId);
        command.Parameters.AddWithValue("public_only", publicOnly);
        command.Parameters.AddWithValue("caller_groups", callerGroups?.ToArray() ?? Array.Empty<string>());
        var chunks = new List<IndexedChunk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            chunks.Add(new IndexedChunk(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3)));

        return chunks;
    }
}
