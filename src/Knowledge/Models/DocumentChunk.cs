namespace RAGNavigator.Knowledge.Models;

/// <summary>
/// Represents a chunk of a document with its metadata and optional embedding vector.
/// This is the core unit of storage and retrieval in the RAG pipeline.
/// </summary>
public sealed class DocumentChunk
{
    public required string ChunkId { get; init; }
    public required string DocumentId { get; init; }
    public required string DocumentTitle { get; init; }
    public required string FileName { get; init; }
    public required string Section { get; init; }
    public required int ChunkIndex { get; init; }
    public required string Content { get; init; }
    public string DocType { get; init; } = "other";
    public string Status { get; init; } = "current";
    public DateOnly? DocumentDate { get; init; }
    public string? DocumentOwner { get; init; }
    public string? DocumentReference { get; init; }
    public string? SupersededBy { get; init; }
    public DateOnly? LastReviewed { get; init; }
    public IReadOnlyList<string> AclGroups { get; init; } = [];
    public string? IndexedText { get; init; }
    public string? ContextualText { get; set; }
    public string GetIndexText() => ContextualText is { Length: > 0 } context
        ? $"{context}\n\n{IndexedText ?? Content}"
        : IndexedText ?? Content;
    public IReadOnlyList<string> SectionPath { get; init; } = [];
    public string? ParentId { get; init; }
    public string? ParentText { get; init; }
    public string? PreviousChunkId { get; init; }
    public string? NextChunkId { get; set; }
    public string ChunkingStrategy { get; init; } = "v1-heading-chars";
    public ReadOnlyMemory<float>? Embedding { get; set; }
}
