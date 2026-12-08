using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Services;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresProfileRebuild(
    NpgsqlDataSource dataSource, PostgresEmbeddingProfile profile, PostgresSearchIndex index, IServiceProvider services)
{
    public async Task<int> RunAsync(IReadOnlyList<string> folders, CancellationToken token)
    {
        if (folders.Count == 0 || !folders.All(Directory.Exists))
            throw new InvalidOperationException("Profile rebuild requires the complete corpus.");

        await PostgresSchema.ApplyAsync(dataSource, token);
        await using var read = dataSource.CreateCommand("SELECT revision FROM knowledge_index");
        var expectedRevision = (long)(await read.ExecuteScalarAsync(token))!;
        var staging = new StagingManifest();
        var processor = ActivatorUtilities.CreateInstance<DocumentProcessor>(services, staging);
        var summary = await processor.IngestDocumentsAsync(folders, token);
        if (summary.FilesFailed != 0 || summary.ChunksIndexed == 0)
            throw new InvalidOperationException("Profile rebuild requires successful ingestion of a nonempty corpus.");

        await using var connection = await dataSource.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT prepare_knowledge_index()";
        var revision = (long)(await command.ExecuteScalarAsync(token))!;
        if (revision != expectedRevision)
            throw new InvalidOperationException("Knowledge index changed during rebuild. Retry against the active index.");

        foreach (var document in staging.Changes)
        {
            await index.UploadAsync(command, document.Chunks, token);
            command.Parameters.Clear();
            command.CommandText = "INSERT INTO knowledge_document (source_id, content_hash) VALUES (@source, @hash)";
            command.Parameters.AddWithValue("source", document.SourceId);
            command.Parameters.AddWithValue("hash", document.ContentHash);
            await command.ExecuteNonQueryAsync(token);
        }

        command.Parameters.Clear();
        command.CommandText = "SELECT publish_knowledge_index(@revision, @profile, @dimensions, @binary)";
        command.Parameters.AddWithValue("revision", revision);
        command.Parameters.AddWithValue("profile", profile.Id);
        command.Parameters.AddWithValue("dimensions", profile.Dimensions);
        command.Parameters.AddWithValue("binary", profile.UsesBinary);
        var version = (int)(await command.ExecuteScalarAsync(token))!;
        await transaction.CommitAsync(token);
        return version;
    }

    private sealed class StagingManifest : IIncrementalSearchIndex
    {
        public IReadOnlyList<IndexedDocumentUpdate> Changes { get; private set; } = [];

        public Task<IndexManifest> ReadManifestAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new IndexManifest(0, new Dictionary<string, string>(StringComparer.Ordinal)));

        public Task ApplyAsync(long revision, IReadOnlyList<IndexedDocumentUpdate> changes,
            IReadOnlyCollection<string>? activeSources, CancellationToken cancellationToken)
        {
            if (activeSources is null)
                throw new InvalidOperationException("The whole corpus must remain available during a profile rebuild.");
            Changes = changes;
            return Task.CompletedTask;
        }
    }
}
