namespace RAGNavigator.Knowledge.Models;

public sealed record IngestionJobStatus(
    Guid Id, string State, IngestionProgress? Progress = null, IngestionSummary? Summary = null, string? Error = null);
