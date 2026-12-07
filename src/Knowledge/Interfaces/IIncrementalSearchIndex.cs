using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IIncrementalSearchIndex
{
    Task<IndexManifest> ReadManifestAsync(CancellationToken cancellationToken);
    Task ApplyAsync(long revision, IReadOnlyList<IndexedDocumentUpdate> changes,
        IReadOnlyCollection<string>? activeSources, CancellationToken cancellationToken);
}

public sealed record IndexManifest(long Revision, IReadOnlyDictionary<string, string> ContentHashes);

public sealed record IndexedDocumentUpdate(string SourceId, string ContentHash, IReadOnlyList<DocumentChunk> Chunks);
