using RAGNavigator.Contracts;

namespace RAGNavigator.Knowledge.Models;

public static class RetrievalContractMapping
{
    public static IReadOnlyList<string> GetSectionPath(string title, string section) =>
        string.IsNullOrEmpty(section) || string.Equals(title, section, StringComparison.Ordinal)
            ? [title]
            : [title, section];

    public static ChunkHit ToChunkHit(this RetrievalResult result, string docType, IReadOnlyList<string> sectionPath)
    {
        ArgumentNullException.ThrowIfNull(result);
        var chunk = result.Chunk;

        return new ChunkHit(
            chunk.ChunkId, chunk.DocumentId, chunk.FileName, sectionPath, docType, chunk.Content, result.Score,
            chunk.DocumentTitle, result.Caption, result.RerankerScore > 0 ? result.RerankerScore : null);
    }
}
