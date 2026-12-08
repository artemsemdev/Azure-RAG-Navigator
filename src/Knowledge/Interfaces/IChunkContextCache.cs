namespace RAGNavigator.Knowledge.Interfaces;

public interface IChunkContextCache
{
    Task<string?> FindAsync(ChunkContextKey key, CancellationToken cancellationToken);
    Task SaveAsync(ChunkContextKey key, string context, CancellationToken cancellationToken);
}

public sealed record ChunkContextKey(string DocumentHash, string ChunkHash, string PromptVersion);
