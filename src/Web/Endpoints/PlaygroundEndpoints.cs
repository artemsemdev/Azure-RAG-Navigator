using System.Net;
using Polly.Timeout;
using RAGNavigator.Contracts;
using RAGNavigator.Web.Agent;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Endpoints;

internal static class PlaygroundEndpoints
{
    internal static void MapPlaygroundEndpoints(this WebApplication app, EndpointAuthOptions auth)
    {
        var routes = app.MapGroup("/api/playground").WithTags("Retrieval playground");
        var offline = string.Equals(app.Configuration["RAGNAV_MODE"], "offline", StringComparison.OrdinalIgnoreCase);
        var local = offline || app.Configuration["Runtime:Profile"] is null or "local";
        if (!local && auth.UseIdentity)
            routes.RequireAuthorization("reindex-admin");
        routes.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var authorized = local
                ? context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address)
                : auth.UseIdentity;
            var validOrigin = !HttpMethods.IsPost(context.Request.Method) || AgentEndpoints.IsSameOrigin(context.Request);
            if (!authorized || !validOrigin)
                return TypedResults.Problem(statusCode: 403);
            context.Response.Headers.CacheControl = "no-store";
            try { return await next(invocation); }
            catch (Exception error) when (Unavailable(error))
            {
                return TypedResults.Problem(statusCode: 503, detail: "The retrieval playground is unavailable.");
            }
        });
        routes.MapGet("", async (IHttpClientFactory clients, CancellationToken token) =>
        {
            using var client = clients.CreateClient("source-library");
            using var response = await client.GetAsync("/library/playground", token);
            return response.IsSuccessStatusCode
                ? Results.Ok(await response.Content.ReadFromJsonAsync<PlaygroundCapabilities>(token))
                : Results.StatusCode((int)response.StatusCode);
        });
        routes.MapPost("", (PlaygroundRequest request, HttpContext context, IHttpClientFactory clients,
            AgentClient agent, ChatOwner owners) => Compare(request, context, clients, agent, owners, auth.UseIdentity))
            .RequireRateLimiting("chat");
    }

    private static async Task<IResult> Compare(PlaygroundRequest request, HttpContext context,
        IHttpClientFactory clients, AgentClient agent, ChatOwner owners, bool useBearer)
    {
        var token = context.RequestAborted;
        var owner = owners.Get(context, useBearer);
        if (owner is null)
            return TypedResults.Unauthorized();
        using var client = clients.CreateClient("source-library");
        using var response = await client.PostAsJsonAsync("/library/playground", request, token);
        if (!response.IsSuccessStatusCode)
            return TypedResults.StatusCode((int)response.StatusCode);
        var columns = await response.Content.ReadFromJsonAsync<PlaygroundColumn[]>(token);
        if (columns is null)
            return TypedResults.StatusCode(502);
        return TypedResults.Ok(await Task.WhenAll(columns.Select(column => AddPackingAsync(column, request.Question, agent, owner, token))));
    }

    private static async Task<PlaygroundColumn> AddPackingAsync(PlaygroundColumn column, string question,
        AgentClient agent, string owner, CancellationToken token)
    {
        try
        {
            var request = new PlaygroundPackRequest(question, column.Hits.Select(hit => hit.Chunk).ToArray());
            using var response = await agent.SendAsync(HttpMethod.Post, "/v1/retrieval/pack", owner, request, null, token);
            if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<HashSet<string>>(token) is { } selected)
                return column with
                {
                    PackedAvailable = true,
                    Hits = column.Hits.Select(hit => hit with
                    {
                        Packed = selected.Contains(hit.Chunk.ChunkId)
                    }).ToArray()
                };
        }
        catch (Exception error) when (Unavailable(error))
        {
            return column;
        }
        return column;
    }

    private static bool Unavailable(Exception error) => error is HttpRequestException or TimeoutRejectedException
        or Polly.CircuitBreaker.BrokenCircuitException;
}
