namespace RAGNavigator.Contracts;

public sealed record PlaygroundRequest(string Question, IReadOnlyList<PlaygroundVariant> Variants);
public sealed record PlaygroundVariant(string Mode = "hybrid", int Top = 5, bool? Contextual = null,
    string? Chunking = null, bool MultiQuery = false, double Threshold = 0.2);
public sealed record PlaygroundCapabilities(bool Offline, bool Reranker, bool VariantIndexes, bool V2Chunking);
public sealed record PlaygroundColumn(PlaygroundVariant Variant, IReadOnlyList<PlaygroundHit> Hits,
    int CandidateCount, double? Recall, double? Ndcg, bool PackedAvailable = false);
public sealed record PlaygroundHit(ChunkHit Chunk, double? FullTextScore, double? VectorScore,
    int Grade, bool Packed = false);
public sealed record PlaygroundPackRequest(string Question, IReadOnlyList<ChunkHit> Chunks);
