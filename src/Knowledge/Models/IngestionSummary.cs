namespace RAGNavigator.Knowledge.Models;

public sealed record IngestionSummary
{
    public required int FoldersRequested { get; init; }
    public required int FilesFound { get; init; }
    public required int FilesProcessed { get; init; }
    public required int ChunksIndexed { get; init; }
    public required int FilesFailed { get; init; }
    public int FilesQuarantined { get; init; }
    public IReadOnlyList<QuarantinedDocument> Quarantine { get; init; } = [];
    public IReadOnlyList<IndexedDocumentProvenance> Provenance { get; init; } = [];
}

public sealed record QuarantinedDocument(string FileName, string Reason, string? ContentHash);

public sealed record IndexedDocumentProvenance(
    string SourcePath, string ContentHash, DateTimeOffset IngestedAt, string? GitCommit, string? GitAuthor);
