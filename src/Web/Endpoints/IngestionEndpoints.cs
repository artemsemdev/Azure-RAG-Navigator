using System.Net;
using System.Text.Json;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Endpoints;

public static class IngestionEndpoints
{
    private const string KnowledgeClientName = "knowledge-admin";

    public static void AddKnowledgeAdminClient(this IServiceCollection services, IConfiguration configuration)
    {
        var address = configuration["Knowledge:Endpoint"];
        if (address is not null && (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || !uri.IsLoopback || uri.Scheme is not ("http" or "https")))
        {
            throw new InvalidOperationException("Knowledge:Endpoint must be an HTTP(S) loopback address.");
        }

        // A retry after the remote queue accepted a POST could enqueue a second job.
#pragma warning disable EXTEXP0001
        services.AddHttpClient(KnowledgeClientName, client =>
        {
            if (address is not null)
                client.BaseAddress = new Uri(address);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
        .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
    }

    public static void MapIngestionEndpoints(this WebApplication app, EndpointAuthOptions auth, string adminKey)
    {
        var group = app.MapGroup("/api/admin/ingestions").WithTags("Index");
        if (auth.UseBearer)
            group.RequireAuthorization("reindex-admin");

        group.MapPost("", (HttpContext context, IHttpClientFactory clients, ILogger<Program> logger, CancellationToken token) =>
            ForwardAsync(null, context, clients, logger, token))
            .RequireRateLimiting("reindex")
            .Produces<IngestionJobStatus>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Queue a corpus ingestion");
        group.MapGet("/{id:guid}", (Guid id, HttpContext context, IHttpClientFactory clients, ILogger<Program> logger, CancellationToken token) =>
            ForwardAsync(id, context, clients, logger, token))
            .Produces<IngestionJobStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Get corpus ingestion status");

        async Task<IResult> ForwardAsync(
            Guid? id, HttpContext context, IHttpClientFactory clients, ILogger<Program> logger, CancellationToken token)
        {
            if (!auth.UseBearer && IndexEndpoints.AuthorizeReindexRequest(context, logger, adminKey, app.Environment) is { } problem)
                return problem;

            using var client = clients.CreateClient(KnowledgeClientName);
            if (client.BaseAddress is null || string.IsNullOrEmpty(adminKey))
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: "Reindex is not configured.");

            var enqueue = id is null;
            var path = enqueue ? "/admin/ingestions" : $"/admin/ingestions/{id}";
            using var request = new HttpRequestMessage(enqueue ? HttpMethod.Post : HttpMethod.Get, path);
            request.Headers.Add("X-Admin-Key", adminKey);

            try
            {
                using var response = await client.SendAsync(request, token);
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
                    return Results.Problem(statusCode: (int)response.StatusCode);
                if (!response.IsSuccessStatusCode)
                    return Results.Problem(statusCode: StatusCodes.Status502BadGateway);

                var job = await response.Content.ReadFromJsonAsync<IngestionJobStatus>(token);
                return job is null
                    ? Results.Problem(statusCode: StatusCodes.Status502BadGateway)
                    : enqueue ? Results.Accepted($"/api/admin/ingestions/{job.Id}", job) : Results.Ok(job);
            }
            catch (Exception error) when (error is HttpRequestException or JsonException)
            {
                return Results.Problem(statusCode: StatusCodes.Status502BadGateway);
            }
        }
    }
}
