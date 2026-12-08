using Microsoft.Extensions.Configuration;
using Npgsql;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed class PostgresEmbeddingProfile
{
    public const string DefaultModel = "qwen3-embedding:0.6b";
    public static PostgresEmbeddingProfile Default { get; } = new(DefaultModel, 1024, "v1-heading-chars", "halfvec");

    public string Model { get; }
    public int Dimensions { get; }
    public string ChunkingStrategy { get; }
    public string Compression { get; }
    public bool UsesBinary => Compression == "binary";
    public string Id => $"{Model}.{Dimensions}.{ChunkingStrategy}.{Compression}";

    public PostgresEmbeddingProfile(string model, int dimensions, string chunkingStrategy, string compression)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Length > 120 || model.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("Set MODEL_EMBEDDINGS to a valid Ollama model name.");
        if (dimensions is not (512 or 768 or 1024) || (dimensions != 1024 && model != DefaultModel))
            throw new InvalidOperationException("Ollama dimensions must be 1024 or a Qwen3 Matryoshka size of 512 or 768.");
        if (chunkingStrategy is not ("v1-heading-chars" or "v2-structure-tokens"))
            throw new InvalidOperationException("Unknown Chunking:Strategy.");
        if (compression is not ("halfvec" or "binary"))
            throw new InvalidOperationException("Postgres:VectorCompression must be halfvec or binary.");

        Model = model;
        Dimensions = dimensions;
        ChunkingStrategy = chunkingStrategy;
        Compression = compression;
    }

    public static PostgresEmbeddingProfile FromConfiguration(IConfiguration configuration) => new(
        configuration["MODEL_EMBEDDINGS"] ?? DefaultModel,
        configuration.GetValue("Ollama:EmbeddingDimensions", 1024),
        configuration["Chunking:Strategy"] ?? Default.ChunkingStrategy,
        configuration["Postgres:VectorCompression"] ?? Default.Compression);

    internal async Task EnsureActiveAsync(NpgsqlCommand command, string sql, CancellationToken token)
    {
        command.CommandText = sql;
        if (await command.ExecuteScalarAsync(token) is not string active || active != Id)
            throw new InvalidOperationException($"Knowledge index profile mismatch. Expected {Id}. Rebuild or restore the matching index before serving requests.");
    }
}
