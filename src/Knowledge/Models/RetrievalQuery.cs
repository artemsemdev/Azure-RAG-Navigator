namespace RAGNavigator.Knowledge.Models;

public sealed record RetrievalQuery(string Text, ReadOnlyMemory<float> Embedding, int Limit = 50)
{
    public IReadOnlyList<string> DocTypes { get; init; } = [];
    public IReadOnlyList<string> SourceIds { get; init; } = [];
    public IReadOnlyList<string> CallerGroups { get; init; } = [];
    public string? Mode { get; init; }
    public bool PublicOnly { get; init; }
    public bool IncludeSuperseded { get; init; }
}

public sealed record RetrievalPage(IReadOnlyList<RetrievalResult> Results, int CandidateCount);
