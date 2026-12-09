using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RAGNavigator.Infrastructure;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Observability;
using RAGNavigator.Knowledge.Search.Postgres;
using RAGNavigator.Knowledge.Service.Mcp;
using RAGNavigator.Knowledge.Services;
using RAGNavigator.ServiceDefaults;

namespace RAGNavigator.Knowledge.Service;

public static partial class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.AddServiceDefaults();
        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics => metrics.AddMeter(RagTelemetry.MeterName))
            .WithTracing(tracing => tracing.AddSource(RagTelemetry.ActivitySourceName, RagTelemetry.ModelSourceName));
        builder.Services.AddProblemDetails();
        builder.Services.AddSingleton<RAGNavigator.Knowledge.Interfaces.IPromptAttackDetector, HeuristicPromptAttackDetector>();
        builder.Services.AddSingleton<IPiiContentSanitizer, ContactPiiSanitizer>();
        builder.Services.AddKnowledgeTools();
        builder.Services.AddSingleton<PlaygroundSearch>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, LocalMcpAuthentication>(LocalMcpAuthentication.SchemeName, _ => { });
        builder.Services.AddAuthorizationBuilder().AddPolicy("mcp", policy =>
            policy.AddAuthenticationSchemes(LocalMcpAuthentication.SchemeName).RequireAuthenticatedUser());
        var offline = string.Equals(builder.Configuration["RAGNAV_MODE"], "offline", StringComparison.OrdinalIgnoreCase);
        var (serveQueries, serveIngestion) = builder.Configuration["Knowledge:Workload"] switch
        {
            null or "combined" => (true, !offline),
            "query" => (true, false),
            "ingestion" when !offline => (false, true),
            _ => throw new InvalidOperationException("The selected Knowledge workload is invalid for this runtime.")
        };
        if (offline)
            builder.Services.AddOfflineServices(builder.Configuration);
        else
            builder.Services.AddLocalModelServices(builder.Configuration, ownsIngestion: serveIngestion);
        if (serveIngestion)
        {
            builder.Services.AddSingleton<DocumentFolderResolver>();
            builder.Services.AddSingleton<IngestionQueue>();
            builder.Services.AddHostedService(services => services.GetRequiredService<IngestionQueue>());
        }

        await using var app = builder.Build();
        if (builder.Configuration.GetValue<bool>("Knowledge:RebuildProfile"))
        {
            if (!serveIngestion)
                throw new InvalidOperationException("Index rebuilds require the Knowledge ingestion workload.");
            var folders = app.Services.GetRequiredService<DocumentFolderResolver>().ResolveFolders();
            if (folders.Error is not null)
                throw new InvalidOperationException(folders.Error);

            var rebuild = app.Services.GetRequiredService<PostgresProfileRebuild>();
            var version = await rebuild.RunAsync(folders.Folders, CancellationToken.None);
            LogPublishedIndex(app.Logger, version);
            return;
        }

        app.UseExceptionHandler();
        app.MapDefaultEndpoints();
        app.UseAuthentication();
        app.UseAuthorization();
        if (serveQueries)
        {
            app.UseWhen(context => context.Request.Path.StartsWithSegments("/mcp"), branch =>
                branch.Use(LocalMcpAuthentication.LimitRequestAsync));
            app.MapSourceLibrary(offline);
            PlaygroundSearch.MapPlaygroundSearch(app, offline);
        }
        if (offline)
        {
            app.UseWhen(context => context.Request.Path.StartsWithSegments("/mcp") && !IsLoopback(context), branch =>
                branch.Run(context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }));
            app.MapMcp("/mcp");
            await app.RunAsync();
            return;
        }

        if (serveQueries)
        {
            app.MapMcp("/mcp").RequireAuthorization("mcp");
            app.MapBaselineEvaluation();
        }

        if (!serveIngestion)
        {
            await app.RunAsync();
            return;
        }

        var admin = app.MapGroup("/admin/ingestions").AddEndpointFilter<AdminKeyFilter>();
        admin.MapPost("", ([FromServices] IngestionQueue queue, DocumentFolderResolver folders) =>
        {
            var resolution = folders.ResolveFolders();
            if (resolution.Error is not null)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: resolution.Error);

            var job = queue.Enqueue(resolution.Folders);
            return job is null
                ? Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, detail: "The ingestion queue is full.")
                : Results.Accepted($"/admin/ingestions/{job.Id}", job);
        });

        admin.MapGet("/{id:guid}", (Guid id, [FromServices] IngestionQueue queue) =>
            queue.Get(id) is { } job ? Results.Ok(job) : Results.NotFound());

        var aliases = app.MapGroup("/admin/index").AddEndpointFilter<AdminKeyFilter>();
        aliases.MapPost("/rebuild", async ([FromServices] IIndexAliasManager? index, CancellationToken token) =>
            index is null
                ? Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable)
                : Results.Ok(new { version = await index.BuildAndSwapAsync(token) }));
        aliases.MapPost("/rollback", async ([FromServices] IIndexAliasManager? index, CancellationToken token) =>
        {
            if (index is null)
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable);

            return await index.RollbackAsync(token) is { } version ? Results.Ok(new { version }) : Results.NotFound();
        });

        var docs = app.MapGroup("/documents").AddEndpointFilter<AdminKeyFilter>();
        docs.MapGet("", async (ISearchIndexService index, CancellationToken token) =>
            Results.Ok(await index.GetIndexedDocumentsAsync(token)));
        docs.MapGet("/{id}/chunks", async (string id, IDocumentChunkReader reader, CancellationToken token) =>
        {
            var chunks = await reader.ReadAsync(id, token);
            return chunks.Count == 0 ? Results.NotFound() : Results.Ok(chunks);
        });

        await app.RunAsync();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Published Knowledge index version {IndexVersion}")]
    private static partial void LogPublishedIndex(ILogger logger, int indexVersion);

    internal static bool IsLoopback(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
            return false;

        var host = context.Request.Host.Host;
        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
    }
}

public sealed class KnowledgeServiceMarker;
