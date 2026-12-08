using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using RAGNavigator.Application.Services;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Service;

internal static partial class BaselineEvaluationEndpoints
{
    internal static void MapBaselineEvaluation(this WebApplication app)
    {
        if (app.Configuration["Runtime:Profile"] is not (null or "local")
            || !app.Configuration.GetValue("Knowledge:EnableBaselineEvaluation", true))
        {
            return;
        }

        app.MapPost("/internal/baseline/threads/{threadId:guid}/runs", RunAsync)
            .RequireAuthorization("mcp")
            .Produces<RunResult>();
    }

    private static async Task<IResult> RunAsync(Guid threadId, RunRequest request,
        [FromServices] BaselineRagPipeline? baseline, CancellationToken cancellationToken)
    {
        if (baseline is null)
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable);
        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 2000 ||
            request.Filters is not null || request.Route is not (null or "auto" or "baseline"))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: "Provide a baseline question of 1–2,000 characters without retrieval filters.");
        }

        var question = InputSanitizer.Sanitize(request.Question).SanitizedInput;
        if (question.Length == 0)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest);

        var started = Stopwatch.GetTimestamp();
        var run = await baseline.ExecuteAsync(question, cancellationToken: cancellationToken);
        var citations = new List<Citation>();
        var seen = new HashSet<int>();
        var answer = CitationPattern().Replace(run.Response.Answer, match =>
        {
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var marker)
                || marker < 1 || marker > run.GroundingResults.Count)
            {
                return match.Value;
            }

            var chunk = run.GroundingResults[marker - 1].Chunk;
            if (seen.Add(marker))
            {
                var quoteLength = Math.Min(1000, chunk.Content.Length);
                if (quoteLength < chunk.Content.Length && char.IsHighSurrogate(chunk.Content[quoteLength - 1]))
                    quoteLength--;
                citations.Add(new Citation(marker, chunk.ChunkId, chunk.DocumentId, chunk.FileName,
                    RetrievalContractMapping.GetSectionPath(chunk.DocumentTitle, chunk.Section),
                    chunk.Content[..quoteLength], chunk.DocumentTitle));
            }

            return "[" + marker.ToString(CultureInfo.InvariantCulture) + "]";
        });

        var result = new RunResult(
            Guid.NewGuid(), threadId, run.GroundingResults.Count == 0 ? "abstained" : "answered",
            answer, citations, run.Usage, (Activity.Current?.TraceId ?? ActivityTraceId.CreateRandom()).ToString(),
            Route: "baseline", DurationMs: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            RetrievedChunks: run.Retrieved.Select(hit =>
                hit.ToChunkHit(hit.Chunk.DocType,
                    RetrievalContractMapping.GetSectionPath(hit.Chunk.DocumentTitle, hit.Chunk.Section))).ToArray());

        return Results.Json(result, ContractJson.Options);
    }

    [GeneratedRegex(@"\[S([0-9]+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CitationPattern();
}
