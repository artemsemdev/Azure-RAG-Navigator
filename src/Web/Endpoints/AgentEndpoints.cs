using System.Net.ServerSentEvents;
using Microsoft.AspNetCore.Http.Features;
using Polly.Timeout;
using RAGNavigator.Application.Services;
using RAGNavigator.Web.Agent;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Endpoints;

internal static partial class AgentEndpoints
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The agent request failed ({ErrorType}).")]
    private static partial void LogAgentFailure(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "prompt_attack_detected at the chat gateway")]
    private static partial void LogPromptAttack(ILogger logger);

    public static void MapAgentEndpoints(this WebApplication app, EndpointAuthOptions auth)
    {
        var promptAttackPolicy = app.Configuration["Security:PromptAttackPolicy"] ?? "block";
        if (promptAttackPolicy is not ("block" or "flag"))
            throw new InvalidOperationException("Security:PromptAttackPolicy must be block or flag.");
        var debug = app.Environment.IsDevelopment() && app.Configuration.GetValue("Security:DebugModeEnabled", true);
        var group = app.MapGroup("/api").WithTags("Agent");
        if (auth.UseIdentity)
            group.RequireAuthorization("chat-user");

        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            if (string.IsNullOrWhiteSpace(app.Configuration["Agent:BffToken"]))
                return TypedResults.Problem(statusCode: 503, detail: "The agent connection is unavailable.");
            if (HttpMethods.IsPost(context.Request.Method) && !IsSameOrigin(context.Request))
                return TypedResults.Problem(statusCode: 403);
            var owner = context.RequestServices.GetRequiredService<ChatOwner>().Get(context, auth.UseIdentity);
            if (owner is null)
                return TypedResults.Problem(statusCode: 401);
            context.Items[typeof(ChatOwner)] = owner;
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                return await next(invocation);
            }
            catch (Exception error) when (error is HttpRequestException or TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
            {
                LogAgentFailure(app.Logger, error.GetType().Name);
                return TypedResults.Problem(statusCode: 503, detail: "The agent is unavailable.");
            }
        });

        group.MapGet("/threads", (HttpContext context, AgentClient agent) =>
            Forward(context, agent, HttpMethod.Get, "/v1/threads"));
        group.MapPost("/threads", (HttpContext context, AgentClient agent) =>
            Forward(context, agent, HttpMethod.Post, "/v1/threads")).RequireRateLimiting("chat");
        group.MapGet("/threads/{id:guid}", (Guid id, HttpContext context, AgentClient agent) =>
            Forward(context, agent, HttpMethod.Get, $"/v1/threads/{id}"));
        group.MapPost("/runs/{id:guid}/cancel", (Guid id, HttpContext context, AgentClient agent) =>
            Forward(context, agent, HttpMethod.Post, $"/v1/runs/{id}/cancel"));
        group.MapPost("/runs/{id:guid}/feedback", (Guid id, FeedbackInput feedback, HttpContext context, AgentClient agent) =>
            feedback.Rating is not (-1 or 1) || feedback.Comment?.Length > 500
                ? Task.FromResult<IResult>(TypedResults.Problem(statusCode: 400, detail: "Choose a rating and limit the comment to 500 characters."))
                : Forward(context, agent, HttpMethod.Post, $"/v1/runs/{id}/feedback", feedback));

        group.MapPost("/threads/{id:guid}/messages/stream", async Task<IResult> (
            Guid id, AgentQuestion input, HttpContext context, AgentClient agent) =>
        {
            if (!app.Configuration.GetValue("Security:ChatEnabled", true))
                return TypedResults.Problem(statusCode: 503, detail: "Chat is temporarily read-only.");
            if (input.Question is null || input.Question.Length > 2000)
                return TypedResults.Problem(statusCode: 400, detail: "Enter a question of at most 2000 characters.");
            var sanitized = InputSanitizer.Sanitize(input.Question);
            var question = sanitized.SanitizedInput;
            if (sanitized.IsSuspicious)
            {
                System.Diagnostics.Activity.Current?.SetTag("security.event", "prompt_attack_detected");
                LogPromptAttack(app.Logger);
                if (promptAttackPolicy == "block")
                    return TypedResults.Problem(statusCode: 422, detail: "The question was declined by the input safety policy.");
            }
            if (question.Length == 0)
                return TypedResults.Problem(statusCode: 400, detail: "Enter a question.");
            var cursor = context.Request.Headers["Last-Event-ID"].FirstOrDefault();
            if (cursor is not null && (!int.TryParse(cursor, out var sequence) || sequence < 0))
                return TypedResults.Problem(statusCode: 400, detail: "The stream cursor is invalid.");

            var response = await Send(context, agent, HttpMethod.Post, $"/v1/threads/{id}/runs/stream",
                new { question, debug = debug && input.Debug }, cursor);
            if (!response.IsSuccessStatusCode)
                return new AgentResponse(response);
            if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                return TypedResults.Problem(statusCode: 502, detail: "The agent did not return an event stream.");

            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            context.Response.Headers["X-Accel-Buffering"] = "no";
            var stream = await response.Content.ReadAsStreamAsync(context.RequestAborted);
            return TypedResults.ServerSentEvents(SseParser.Create(stream).EnumerateAsync(context.RequestAborted));
        }).RequireRateLimiting("chat").WithMetadata(new RateLimitingExtensions.ChatStream());
    }

    internal static bool IsSameOrigin(HttpRequest request)
    {
        if (request.Headers["Sec-Fetch-Site"] == "cross-site")
            return false;
        return !request.Headers.TryGetValue("Origin", out var origin) ||
            string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<IResult> Forward(HttpContext context, AgentClient agent, HttpMethod method,
        string path, object? body = null) => new AgentResponse(await Send(context, agent, method, path, body));

    private static async Task<HttpResponseMessage> Send(HttpContext context, AgentClient agent, HttpMethod method,
        string path, object? body, string? cursor = null)
    {
        var response = await agent.SendAsync(method, path, (string)context.Items[typeof(ChatOwner)]!, body, cursor,
            context.RequestAborted);
        context.Response.RegisterForDispose(response);
        return response;
    }

    private sealed record AgentResponse(HttpResponseMessage Message) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            context.Response.StatusCode = (int)Message.StatusCode;
            if (Message.Headers.RetryAfter is { } retry)
                context.Response.Headers.RetryAfter = retry.ToString();
            var mediaType = Message.Content.Headers.ContentType?.MediaType;
            if (mediaType is "application/json" or "application/problem+json")
            {
                context.Response.ContentType = Message.Content.Headers.ContentType!.ToString();
                await Message.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            }
        }
    }

    internal sealed record AgentQuestion(string? Question, bool Debug = false);
    internal sealed record FeedbackInput(int Rating, string? Comment);
}
