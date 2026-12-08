using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using RAGNavigator.Application.Models;
using RAGNavigator.Application.Services;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Endpoints;

public static class ChatEndpoints
{
    public static void MapChatEndpoints(this WebApplication app, EndpointAuthOptions endpointAuth)
    {
        var debugEnabled = app.Configuration.GetValue("Security:DebugModeEnabled", app.Environment.IsDevelopment());
        var offline = string.Equals(app.Configuration["RAGNAV_MODE"], "offline", StringComparison.OrdinalIgnoreCase);
        var chatApiKey = app.Configuration.GetValue<string>("Security:ChatApiKey") ?? "";
        var requireChatApiKey = app.Configuration.GetValue("Security:RequireChatApiKey", false);

        var chatEndpoint = app.MapPost("/api/chat", async Task<Results<Ok<ChatResponse>, ProblemHttpResult>> (
            HttpContext httpContext,
            ChatRequest request,
            [FromServices] BaselineRagPipeline? orchestrator,
            ILogger<Program> logger,
            CancellationToken cancellationToken) =>
        {
            if (orchestrator is null)
                return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                    detail: "Local chat is unavailable until retrieval is configured.");

            var chatAuthResult = AuthorizeChatRequest(httpContext, logger, chatApiKey, requireChatApiKey);
            if (chatAuthResult is not null)
                return chatAuthResult;

            if (string.IsNullOrWhiteSpace(request.Question))
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Question is required.");

            if (request.Question.Length > 2000)
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "Question must be 2000 characters or fewer.");

            var sanitized = InputSanitizer.Sanitize(request.Question);

            if (sanitized.IsSuspicious)
            {
                logger.LogWarning(
                    "Prompt injection detected from {IP}: {Patterns}",
                    httpContext.Connection.RemoteIpAddress,
                    string.Join(", ", sanitized.MatchedPatterns));
            }

            var allowDebug = request.DebugMode && debugEnabled;

            var response = await orchestrator.AskAsync(
                sanitized.SanitizedInput,
                allowDebug,
                cancellationToken);

            if (response.Debug is not null)
            {
                response = response with
                {
                    Debug = response.Debug with
                    {
                        FullPrompt = StripSystemPrompt(response.Debug.FullPrompt)
                    }
                };
            }

            return TypedResults.Ok(offline ? response with { Mode = "offline" } : response);
        })
        .RequireRateLimiting("chat")
        .WithTags("Chat")
        .WithSummary("Ask a question")
        .WithDescription("Generates a grounded answer with citations from indexed documents.")
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status500InternalServerError)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        if (endpointAuth.UseBearer)
            chatEndpoint.RequireAuthorization("chat-user");
    }

    private static ProblemHttpResult? AuthorizeChatRequest(
        HttpContext context,
        ILogger logger,
        string configuredKey,
        bool requireKey)
    {
        if (string.IsNullOrEmpty(configuredKey))
        {
            if (!requireKey)
                return null;

            logger.LogError("Chat endpoint disabled because Security:ChatApiKey is required but not configured.");
            return TypedResults.Problem(
                detail: "Chat authentication is not configured.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var providedKey = context.Request.Headers["X-Chat-Key"].FirstOrDefault();
        if (IsFixedTimeSecretValid(providedKey, configuredKey))
            return null;

        logger.LogWarning(
            "Unauthorized chat attempt from {IP}",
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

    private static string StripSystemPrompt(string fullPrompt)
    {
        const string marker = "## Retrieved Context";
        var idx = fullPrompt.IndexOf(marker, StringComparison.Ordinal);
        return idx >= 0 ? fullPrompt[idx..] : "[System prompt hidden]";
    }
}

public record ChatRequest(string Question, bool DebugMode = false);
