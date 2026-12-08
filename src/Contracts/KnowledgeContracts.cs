using System.Text.Json.Serialization;

namespace RAGNavigator.Contracts;

public sealed record ChunkHit(
    string ChunkId, string SourceId, string FileName, IReadOnlyList<string> SectionPath,
    string DocType, string Content, double Score, string? Title = null,
    string? Caption = null, double? RerankerScore = null, string? Status = null,
    string? SupersededBy = null, DateOnly? DocumentDate = null, DateOnly? LastReviewed = null,
    IReadOnlyList<string>? Supersedes = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SearchKnowledgeBaseInput(
    string Query, int? Top = null, SearchFilters? Filters = null, string? EmbeddingQuery = null, bool? MetadataOnly = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SearchFilters(
    IReadOnlyList<string>? DocTypes = null, IReadOnlyList<string>? SourceIds = null, bool? IncludeSuperseded = null);

public sealed record SearchKnowledgeBaseOutput(IReadOnlyList<ChunkHit> Results, string IndexVersion, int CandidateCount);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GetChunkInput(string ChunkId, string? Expand = null);

public sealed record GetChunkOutput(ChunkHit Chunk, IReadOnlyList<ChunkHit> Expanded);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListDocumentsInput(
    IReadOnlyList<string>? DocTypes = null, int? Limit = null, string? Cursor = null);

public sealed record ListDocumentsOutput(IReadOnlyList<KnowledgeDocument> Documents, string? NextCursor = null);

public sealed record KnowledgeDocument(
    string SourceId, string FileName, string Title, string DocType, string Status,
    int ChunkCount, DateTime LastIndexedAt);
