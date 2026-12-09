using System.Net.Http.Headers;
using Microsoft.AspNetCore.WebUtilities;
using Polly.Timeout;
using RAGNavigator.Web.Agent;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Endpoints;

internal static class SourceEndpoints
{
    internal static void AddSourceLibraryClient(this IServiceCollection services, IConfiguration configuration) =>
        services.AddHttpClient("source-library", client =>
        {
            client.BaseAddress = new Uri(configuration["Knowledge:Endpoint"] ?? "https+http://knowledge-service");
            if (configuration["Knowledge:McpToken"] is { Length: > 0 } secret)
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static void MapSourceEndpoints(this WebApplication app, EndpointAuthOptions auth)
    {
        var routes = app.MapGroup("/api/sources").WithTags("Sources");
        if (auth.UseIdentity)
            routes.RequireAuthorization("chat-user");
        routes.AddEndpointFilter((context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<ChatOwner>().Get(context.HttpContext, auth.UseIdentity) is not null
                ? next(context) : ValueTask.FromResult<object?>(TypedResults.Unauthorized()));
        routes.MapGet("", (string? type, string? q, string? after, IHttpClientFactory clients, HttpContext context) =>
            Forward(QueryHelpers.AddQueryString("/library/documents", new Dictionary<string, string?>
            { ["type"] = type, ["q"] = q, ["after"] = after }), clients, context));
        routes.MapGet("/{id}/chunks", (string id, IHttpClientFactory clients, HttpContext context) =>
            Forward($"/library/documents/{Uri.EscapeDataString(id)}/chunks", clients, context));
        routes.MapGet("/chunks/{id}", (string id, IHttpClientFactory clients, HttpContext context) =>
            Forward($"/library/chunks/{Uri.EscapeDataString(id)}", clients, context));
    }

    private static async Task Forward(string target, IHttpClientFactory clients, HttpContext context)
    {
        try
        {
            using var client = clients.CreateClient("source-library");
            using var response = await client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.Headers.CacheControl = "no-store";
            if (response.IsSuccessStatusCode)
            {
                context.Response.ContentType = "application/json";
                await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            }
        }
        catch (Exception error) when (!context.Response.HasStarted &&
            error is HttpRequestException or TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            context.Response.StatusCode = 503;
        }
    }
}
