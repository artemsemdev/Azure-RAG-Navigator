using RAGNavigator.Contracts;

namespace RAGNavigator.Knowledge.Models;

public static class RetrievalContractMapping
{
    public static IReadOnlyList<string> GetSectionPath(DocumentChunk chunk) =>
        chunk.SectionPath.Count == 0 ? GetSectionPath(chunk.DocumentTitle, chunk.Section) : chunk.SectionPath;

    public static IReadOnlyList<string> GetSectionPath(string title, string section) =>
        string.IsNullOrEmpty(section) || string.Equals(title, section, StringComparison.Ordinal)
            ? [title]
            : [title, section];

    public static string StatusForDocumentList(string status) => status == "proposed" ? "draft" : status;

    public static string DocTypeForContract(string docType) => docType == "onboarding" ? "guide" : docType;

    public static IReadOnlyList<string> ExpandContractDocTypes(IReadOnlyList<string>? types) =>
        types?.Contains("guide", StringComparer.Ordinal) == true ? [.. types, "onboarding"] : types ?? [];

    public static ChunkHit ToChunkHit(this RetrievalResult result, string docType, IReadOnlyList<string> sectionPath)
    {
        ArgumentNullException.ThrowIfNull(result);
        var chunk = result.Chunk;

        return new ChunkHit(
            chunk.ChunkId, chunk.DocumentId, chunk.FileName, sectionPath, DocTypeForContract(docType), chunk.Content, result.Score,
            chunk.DocumentTitle, result.Caption, result.RerankerScore,
            chunk.Status == "current" ? null : chunk.Status, chunk.SupersededBy, chunk.DocumentDate, chunk.LastReviewed,
            result.Supersedes.Count == 0 ? null : result.Supersedes);
    }
}
