using Microsoft.AspNetCore.Mvc;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Service.Mcp;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Service;

internal static class SourceLibrary
{
    public static void MapSourceLibrary(this WebApplication app, bool offline)
    {
        var routes = app.MapGroup("/library");
        if (offline)
            routes.AddEndpointFilter((context, next) => Program.IsLoopback(context.HttpContext)
                ? next(context) : ValueTask.FromResult<object?>(TypedResults.StatusCode(403)));
        else
            routes.RequireAuthorization("mcp");

        routes.MapGet("/documents", async Task<IResult> (string? type, string? q, string? after,
            [FromServices] IMcpKnowledgeReader? reader, HttpContext context, CancellationToken token) =>
        {
            if (q?.Length > 120 || (after is not null && !ValidId(after, 64)))
                return TypedResults.BadRequest();
            if (reader is null)
                return TypedResults.StatusCode(503);
            var types = RetrievalContractMapping.ExpandContractDocTypes(type is null or "" ? [] : [type]);
            return TypedResults.Ok(await reader.ListDocumentsAsync(types, 40, after ?? "", token, q?.Trim(), KnowledgeTools.CallerGroups(context.User)));
        });
        routes.MapGet("/documents/{id}/chunks", async Task<IResult> (string id, [FromServices] IDocumentChunkReader? reader, HttpContext context, CancellationToken token) =>
        {
            if (!ValidId(id, 64))
                return TypedResults.BadRequest();
            if (reader is null)
                return TypedResults.StatusCode(503);
            var chunks = await reader.ReadVisibleAsync(id, KnowledgeTools.CallerGroups(context.User), token);
            return chunks.Count == 0 ? TypedResults.NotFound() : TypedResults.Ok(chunks);
        });
        routes.MapGet("/chunks/{id}", async Task<IResult> (string id, [FromServices] IMcpKnowledgeReader? reader, HttpContext context, CancellationToken token) =>
        {
            if (!ValidId(id, 128))
                return TypedResults.BadRequest();
            if (reader is null)
                return TypedResults.StatusCode(503);
            var chunk = await reader.FetchChunkAsync(new GetChunkInput(id), token, KnowledgeTools.CallerGroups(context.User));
            return chunk is null ? TypedResults.NotFound() : TypedResults.Ok(chunk.Chunk);
        });
    }

    private static bool ValidId(string id, int maxLength) => id.Length > 0 && id.Length <= maxLength &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
