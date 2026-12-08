using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Application.Models;

public sealed record BaselineExecution(
    ChatResponse Response,
    IReadOnlyList<RetrievalResult> Retrieved,
    IReadOnlyList<RetrievalResult> GroundingResults,
    Usage Usage);
