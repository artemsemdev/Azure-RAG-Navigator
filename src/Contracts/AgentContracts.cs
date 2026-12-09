using System.Text.Json.Serialization;

namespace RAGNavigator.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RunRequest(string Question, string? Route = null, RunFilters? Filters = null, bool? Debug = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RunFilters(IReadOnlyList<string>? DocTypes = null, bool? IncludeSuperseded = null);

public sealed record Citation(
    int Marker, string ChunkId, string SourceId, string FileName, IReadOnlyList<string> SectionPath,
    string Quote, string? Title = null);

public sealed record Usage(
    int InputTokens, int OutputTokens, int ModelCalls, int? CachedInputTokens = null,
    int? ToolCalls = null, decimal? EstimatedCostUsd = null, TierUsage? Tiers = null);

public sealed record ModelTierUsage(int InputTokens, int OutputTokens, int ModelCalls);

public sealed record TierUsage(ModelTierUsage? Fast = null, ModelTierUsage? Reasoning = null);

public sealed record RunResult(
    Guid RunId, Guid ThreadId, string Status, string Answer, IReadOnlyList<Citation> Citations, Usage Usage,
    string TraceId, string? Route = null, double? Groundedness = null, long? DurationMs = null,
    IReadOnlyList<ChunkHit>? RetrievedChunks = null, VerificationReport? Verification = null,
    string? Disposition = null, string? GenerationPrompt = null, IReadOnlyList<string>? GradedChunkIds = null);

public sealed record VerificationReport(
    bool Grounded, IReadOnlyList<string> UnsupportedClaims, int InvalidCitations, bool LowConfidence,
    string? SkippedReason = null);

public sealed record ThreadSummary(
    Guid ThreadId, DateTime CreatedAt, IReadOnlyList<ThreadMessage> Messages, string? Title = null);

public sealed record ThreadMessage(
    string Role, string Content, Guid? RunId = null, IReadOnlyList<Citation>? Citations = null);

public sealed record ContractProblem(
    string Type, string Title, int Status, string? Detail = null, string? Code = null, string? TraceId = null);
