namespace RAGNavigator.Knowledge.Models;

/// <summary>
/// A scored chunk returned from the search index during retrieval.
/// </summary>
public sealed class RetrievalResult
{
    public required DocumentChunk Chunk { get; init; }
    public required double Score { get; init; }
    public double? RerankerScore { get; init; }
    public double? FullTextScore { get; init; }
    public double? VectorScore { get; init; }
    public string? Caption { get; init; }
    public IReadOnlyList<string> Supersedes { get; init; } = [];
}
