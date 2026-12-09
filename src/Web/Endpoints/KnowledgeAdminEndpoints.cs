using Polly.Timeout;
using RAGNavigator.Contracts;
using RAGNavigator.Web.Agent;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Endpoints;

internal static class KnowledgeAdminEndpoints
{
    internal static void MapKnowledgeAdminEndpoints(this WebApplication app, EndpointAuthOptions auth)
    {
        if (!auth.UseOidc)
            return;

        var routes = app.MapGroup("/api/admin/knowledge").WithTags("Knowledge administration")
            .RequireAuthorization("reindex-admin");

        routes.MapPost("/ingestions", (HttpContext context, IHttpClientFactory clients, ChatOwner owners, CallerContextSigner signer) =>
            Forward(HttpMethod.Post, "/admin/ingestions", context, clients, owners, signer));
        routes.MapGet("/ingestions/{id:guid}", (Guid id, HttpContext context, IHttpClientFactory clients, ChatOwner owners, CallerContextSigner signer) =>
            Forward(HttpMethod.Get, $"/admin/ingestions/{id}", context, clients, owners, signer));
        routes.MapPost("/index/rebuild", (HttpContext context, IHttpClientFactory clients, ChatOwner owners, CallerContextSigner signer) =>
            Forward(HttpMethod.Post, "/admin/index/rebuild", context, clients, owners, signer));
        routes.MapPost("/index/rollback", (HttpContext context, IHttpClientFactory clients, ChatOwner owners, CallerContextSigner signer) =>
            Forward(HttpMethod.Post, "/admin/index/rollback", context, clients, owners, signer));
    }

    private static async Task Forward(HttpMethod method, string target, HttpContext context,
        IHttpClientFactory clients, ChatOwner owners, CallerContextSigner signer)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (method == HttpMethod.Post && !AgentEndpoints.IsSameOrigin(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (owners.Get(context, useBearer: true) is not { } owner || signer.ForOwner(owner) is not { } caller)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        try
        {
            using var client = clients.CreateClient("knowledge-admin");
            using var request = new HttpRequestMessage(method, target);
            request.Headers.Add(SignedCallerContext.HeaderName, caller);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            if (response.Headers.Location is { IsAbsoluteUri: false } location &&
                location.OriginalString.StartsWith("/admin/ingestions/", StringComparison.Ordinal))
            {
                context.Response.Headers.Location = "/api/admin/knowledge" + location.OriginalString["/admin".Length..];
            }
            if (response.Content.Headers.ContentType?.MediaType is "application/json" or "application/problem+json")
            {
                context.Response.ContentType = response.Content.Headers.ContentType.ToString();
                await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            }
        }
        catch (Exception error) when (!context.Response.HasStarted &&
            error is HttpRequestException or TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
    }
}
