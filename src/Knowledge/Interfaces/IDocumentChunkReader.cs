namespace RAGNavigator.Knowledge.Interfaces;

public interface IDocumentChunkReader
{
    Task<IReadOnlyList<IndexedChunk>> ReadAsync(string sourceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<IndexedChunk>> ReadPublicAsync(string sourceId, CancellationToken cancellationToken = default);
}

public sealed record IndexedChunk(string ChunkId, int Position, string Section, string Content);
