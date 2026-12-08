using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Endpoints;

public static class IndexEndpoints
{
    public static void MapIndexEndpoints(this WebApplication app, EndpointAuthOptions endpointAuth, bool offline)
    {
        var adminKey = app.Configuration.GetValue<string>("Security:AdminApiKey") ?? "";

        if (!offline)
            app.MapIngestionEndpoints(endpointAuth, adminKey);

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

    internal static ProblemHttpResult? AuthorizeReindexRequest(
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
