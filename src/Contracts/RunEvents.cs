using System.Text.Json.Serialization;

namespace RAGNavigator.Contracts;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RunStartedEvent), "run.started")]
[JsonDerivedType(typeof(NodeStartedEvent), "node.started")]
[JsonDerivedType(typeof(NodeCompletedEvent), "node.completed")]
[JsonDerivedType(typeof(RetrievalResultsEvent), "retrieval.results")]
[JsonDerivedType(typeof(TokenEvent), "token")]
[JsonDerivedType(typeof(CitationsEvent), "citations")]
[JsonDerivedType(typeof(RunCompletedEvent), "run.completed")]
[JsonDerivedType(typeof(RunFailedEvent), "run.failed")]
public abstract record RunEvent(Guid RunId, long Seq, DateTime Ts);

public sealed record RunStartedEvent(Guid RunId, long Seq, DateTime Ts, RunStartedData Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record NodeStartedEvent(Guid RunId, long Seq, DateTime Ts, NodeStartedData Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record NodeCompletedEvent(Guid RunId, long Seq, DateTime Ts, NodeCompletedData Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record RetrievalResultsEvent(Guid RunId, long Seq, DateTime Ts, RetrievalResultsData Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record TokenEvent(Guid RunId, long Seq, DateTime Ts, TokenData Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record CitationsEvent(Guid RunId, long Seq, DateTime Ts, CitationsData Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record RunCompletedEvent(Guid RunId, long Seq, DateTime Ts, RunResult Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record RunFailedEvent(Guid RunId, long Seq, DateTime Ts, ContractProblem Data)
    : RunEvent(RunId, Seq, Ts);

public sealed record RunStartedData(Guid ThreadId, string? GraphVersion = null);
public sealed record NodeStartedData(string Node, int Step);
public sealed record NodeCompletedData(string Node, int Step, long DurationMs, string? Summary = null);
public sealed record RetrievalResultsData(
    string Query, IReadOnlyList<ChunkHit> Results, int? Attempt = null, bool? Packed = null,
    int? ContextTokens = null, bool? Truncated = null);
public sealed record TokenData(string Delta);
public sealed record CitationsData(IReadOnlyList<Citation> Citations);
