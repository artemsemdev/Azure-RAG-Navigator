using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Application.Models;
using RAGNavigator.Application.Services;
using RAGNavigator.Web.Configuration;
using RAGNavigator.Web.Services;

namespace RAGNavigator.Web.Endpoints;

public static class IndexEndpoints
{
    public static void MapIndexEndpoints(this WebApplication app, EndpointAuthOptions endpointAuth)
    {
        var adminKey = app.Configuration.GetValue<string>("Security:AdminApiKey") ?? "";

        var reindexEndpoint = app.MapPost("/api/index/reindex", async Task<Results<Ok<ReindexResponse>, ProblemHttpResult>> (
            HttpContext httpContext,
            [FromServices] DocumentProcessor? processor,
            DocumentFolderResolver folderResolver,
            ILogger<Program> logger,
            CancellationToken cancellationToken) =>
        {
            if (processor is null)
                return SearchUnavailable();

            if (!endpointAuth.UseBearer)
            {
                var authResult = AuthorizeReindexRequest(httpContext, logger, adminKey, app.Environment);
                if (authResult is not null)
                    return authResult;
            }

            var resolution = folderResolver.ResolveFolders();
            if (resolution.Error is not null)
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: resolution.Error);

            var summary = await processor.IngestDocumentsAsync(resolution.Folders, cancellationToken);

            return TypedResults.Ok(new ReindexResponse(
                "Indexing complete.", summary.ChunksIndexed, summary.FilesFound,
                summary.FilesProcessed, summary.FilesFailed));
        })
        .RequireRateLimiting("reindex")
        .WithTags("Index")
        .WithSummary("Reindex the document corpus")
        .WithDescription("Indexes the configured document folders and returns processing counts.")
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status500InternalServerError)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        if (endpointAuth.UseBearer)
            reindexEndpoint.RequireAuthorization("reindex-admin");

        app.MapGet("/api/index/documents", async Task<Results<Ok<IReadOnlyList<SourceDocument>>, ProblemHttpResult>> (
            [FromServices] ISearchIndexService? indexService,
            CancellationToken cancellationToken) =>
        {
            if (indexService is null)
                return SearchUnavailable();

            var documents = await indexService.GetIndexedDocumentsAsync(cancellationToken);
            return TypedResults.Ok(documents);
        })
        .WithTags("Index")
        .WithSummary("List indexed documents")
        .WithDescription("Returns document metadata for the active search index.")
        .ProducesProblem(StatusCodes.Status500InternalServerError)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static ProblemHttpResult SearchUnavailable() =>
        TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            detail: "Local indexing is unavailable until retrieval is configured.");

    private static ProblemHttpResult? AuthorizeReindexRequest(
        HttpContext context,
        ILogger logger,
        string configuredKey,
        IWebHostEnvironment environment)
    {
        if (string.IsNullOrEmpty(configuredKey))
        {
            if (environment.IsDevelopment())
                return null;

            logger.LogError("Reindex endpoint disabled because Security:AdminApiKey is not configured.");
            return TypedResults.Problem(
                detail: "Reindex is not configured.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var providedKey = context.Request.Headers["X-Admin-Key"].FirstOrDefault();
        if (IsFixedTimeSecretValid(providedKey, configuredKey))
            return null;

        logger.LogWarning(
            "Unauthorized reindex attempt from {IP}",
            context.Connection.RemoteIpAddress);
        return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized);
    }

    private static bool IsFixedTimeSecretValid(string? providedKey, string configuredKey)
    {
        if (string.IsNullOrEmpty(providedKey) || string.IsNullOrEmpty(configuredKey))
            return false;

        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedKey));
        var configuredHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey));

        return CryptographicOperations.FixedTimeEquals(providedHash, configuredHash);
    }
}

public sealed record ReindexResponse(string Message, int ChunksIndexed, int FilesFound, int FilesProcessed, int FilesFailed);
