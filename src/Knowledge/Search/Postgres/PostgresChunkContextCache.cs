using Npgsql;
using RAGNavigator.Knowledge.Interfaces;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresChunkContextCache(NpgsqlDataSource dataSource) : IChunkContextCache
{
    public async Task<string?> FindAsync(ChunkContextKey key, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT context FROM knowledge_chunk_context
            WHERE document_hash = @document AND chunk_hash = @chunk AND prompt_version = @version
            """);
        AddKey(command, key);
        return (string?)await command.ExecuteScalarAsync(cancellationToken);
    }

    public async Task SaveAsync(ChunkContextKey key, string context, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO knowledge_chunk_context (document_hash, chunk_hash, prompt_version, context)
            VALUES (@document, @chunk, @version, @context) ON CONFLICT DO NOTHING
            """);
        AddKey(command, key);
        command.Parameters.AddWithValue("context", context);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddKey(NpgsqlCommand command, ChunkContextKey key)
    {
        command.Parameters.AddWithValue("document", key.DocumentHash);
        command.Parameters.AddWithValue("chunk", key.ChunkHash);
        command.Parameters.AddWithValue("version", key.PromptVersion);
    }
}
