using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using RAGNavigator.Application.Configuration;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Application.Models;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Observability;
using Usage = RAGNavigator.Contracts.Usage;

namespace RAGNavigator.Application.Services;

/// <summary>
/// Orchestrates the full RAG pipeline: embed query → retrieve → build prompt → generate answer.
/// </summary>
public sealed class BaselineRagPipeline
{
    private readonly IEmbeddingService _embeddingService;
    private readonly IRetrievalService _retrievalService;
    private readonly IChatCompletionService _chatService;
    private readonly RagOptions _options;
    private readonly ILogger<BaselineRagPipeline> _logger;

    public BaselineRagPipeline(
        IEmbeddingService embeddingService,
        IRetrievalService retrievalService,
        IChatCompletionService chatService,
        RagOptions options,
        ILogger<BaselineRagPipeline> logger)
    {
        _embeddingService = embeddingService;
        _retrievalService = retrievalService;
        _chatService = chatService;
        _options = options;
        _logger = logger;
    }

    public async Task<ChatResponse> AskAsync(
        string question,
        bool includeDebugInfo = false,
        CancellationToken cancellationToken = default) =>
        (await ExecuteAsync(question, includeDebugInfo, cancellationToken)).Response;

    public async Task<BaselineExecution> ExecuteAsync(
        string question, bool includeDebugInfo = false, CancellationToken cancellationToken = default)
    {
        var totalStopwatch = Stopwatch.StartNew();
        using var activity = RagTelemetry.StartActivity("rag.query");
        var questionFingerprint = CreateQuestionFingerprint(question);

        activity?.SetTag("rag.question.length", question.Length);
        activity?.SetTag("rag.question.fingerprint", questionFingerprint);
        activity?.SetTag("rag.debug", includeDebugInfo);

        _logger.LogInformation(
            "Processing question ({QuestionLength} chars, fingerprint: {QuestionFingerprint})",
            question.Length,
            questionFingerprint);

        try
        {
            // Step 1: Generate embedding for the query
            var embeddingStopwatch = Stopwatch.StartNew();
            var (queryEmbedding, embeddingUsage) = _embeddingService is IUsageReportingEmbeddingService meteredEmbedding
                ? await meteredEmbedding.EmbedQueryWithUsageAsync(question, cancellationToken)
                : (await _embeddingService.GenerateEmbeddingAsync(question, cancellationToken), new Usage(0, 0, 1));
            embeddingStopwatch.Stop();

            // Step 2: Hybrid retrieval (keyword + vector) with semantic re-ranking
            var searchStopwatch = Stopwatch.StartNew();
            var results = await _retrievalService.SearchAsync(question, queryEmbedding, _options.TopK, cancellationToken);
            searchStopwatch.Stop();

            // Filter out low-relevance results
            var relevantResults = results
                .Where(r => r.Score >= _options.MinimumRelevanceScore)
                .ToList();

            activity?.SetTag("rag.retrieved_chunks", results.Count);
            activity?.SetTag("rag.relevant_chunks", relevantResults.Count);

            _logger.LogInformation("Retrieved {Count} relevant chunks (of {Total} total)",
                relevantResults.Count, results.Count);

            if (relevantResults.Count == 0)
            {
                _logger.LogInformation("No relevant context found; returning deterministic insufficient-context response");

                var emptyPrompt = includeDebugInfo
                    ? PromptBuilder.BuildUserPrompt(question, relevantResults)
                    : string.Empty;

                totalStopwatch.Stop();
                RagTelemetry.RecordQuery(
                    totalStopwatch.Elapsed.TotalMilliseconds,
                    embeddingStopwatch.Elapsed.TotalMilliseconds,
                    searchStopwatch.Elapsed.TotalMilliseconds,
                    llmDurationMs: 0,
                    retrievedChunks: results.Count,
                    relevantChunks: relevantResults.Count,
                    citationsCount: 0,
                    noContext: true,
                    includeDebugInfo);

                activity?.SetTag("rag.no_context", true);
                activity?.SetStatus(ActivityStatusCode.Ok);

                var abstention = new ChatResponse
                {
                    Answer = PromptBuilder.InsufficientContextAnswer,
                    Citations = [],
                    Debug = includeDebugInfo ? BuildDebugInfo(relevantResults, emptyPrompt) : null,
                };
                return new BaselineExecution(abstention, results, relevantResults, embeddingUsage);
            }

            // Step 3: Build grounded prompt
            var userPrompt = PromptBuilder.BuildUserPrompt(question, relevantResults);

            // Step 4: Generate answer
            var llmStopwatch = Stopwatch.StartNew();
            var (answer, chatUsage) = _chatService is IUsageReportingChatService meteredChat
                ? await meteredChat.GenerateWithUsageAsync(PromptBuilder.SystemPrompt, userPrompt, cancellationToken)
                : (await _chatService.GenerateAnswerAsync(PromptBuilder.SystemPrompt, userPrompt, cancellationToken), new Usage(0, 0, 1));
            llmStopwatch.Stop();

            // Step 5: Extract citations
            var citations = PromptBuilder.ExtractCitations(answer, relevantResults);

            totalStopwatch.Stop();
            RagTelemetry.RecordQuery(
                totalStopwatch.Elapsed.TotalMilliseconds,
                embeddingStopwatch.Elapsed.TotalMilliseconds,
                searchStopwatch.Elapsed.TotalMilliseconds,
                llmStopwatch.Elapsed.TotalMilliseconds,
                retrievedChunks: results.Count,
                relevantChunks: relevantResults.Count,
                citationsCount: citations.Count,
                noContext: false,
                includeDebugInfo);

            activity?.SetTag("rag.citations", citations.Count);
            activity?.SetTag("rag.no_context", false);
            activity?.SetStatus(ActivityStatusCode.Ok);

            // Build response
            var response = new ChatResponse
            {
                Answer = answer,
                Citations = citations,
                Debug = includeDebugInfo ? BuildDebugInfo(relevantResults, userPrompt) : null
            };

            var usage = new Usage(
                embeddingUsage.InputTokens + chatUsage.InputTokens,
                embeddingUsage.OutputTokens + chatUsage.OutputTokens,
                embeddingUsage.ModelCalls + chatUsage.ModelCalls,
                CachedInputTokens: embeddingUsage.CachedInputTokens is null && chatUsage.CachedInputTokens is null
                    ? null
                    : embeddingUsage.CachedInputTokens.GetValueOrDefault() + chatUsage.CachedInputTokens.GetValueOrDefault());
            return new BaselineExecution(response, results, relevantResults, usage);
        }
        catch (Exception ex)
        {
            totalStopwatch.Stop();
            RagTelemetry.RecordQueryError(totalStopwatch.Elapsed.TotalMilliseconds, ex.GetType().Name);
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }
    }

    private static DebugInfo BuildDebugInfo(IReadOnlyList<RetrievalResult> results, string fullPrompt)
    {
        return new DebugInfo
        {
            FullPrompt = fullPrompt,
            RetrievedChunks = results.Select(r => new RetrievedChunkDebug
            {
                ChunkId = r.Chunk.ChunkId,
                FileName = r.Chunk.FileName,
                Section = r.Chunk.Section,
                Score = r.Score,
                RerankerScore = r.RerankerScore,
                Caption = r.Caption,
                ContentPreview = r.Chunk.Content.Length > 300
                    ? r.Chunk.Content[..300] + "..."
                    : r.Chunk.Content
            }).ToList()
        };
    }

    private static string CreateQuestionFingerprint(string question)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(question));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }
}
