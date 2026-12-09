using RAGNavigator.Contracts;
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
            IMcpKnowledgeReader reader, CancellationToken token) =>
        {
            if (q?.Length > 120 || (after is not null && !ValidId(after, 64)))
                return TypedResults.BadRequest();
            var types = RetrievalContractMapping.ExpandContractDocTypes(type is null or "" ? [] : [type]);
            return TypedResults.Ok(await reader.ListPublicDocumentsAsync(types, 40, after ?? "", token, q?.Trim()));
        });
        routes.MapGet("/documents/{id}/chunks", async Task<IResult> (string id, IDocumentChunkReader reader, CancellationToken token) =>
        {
            if (!ValidId(id, 64))
                return TypedResults.BadRequest();
            var chunks = await reader.ReadPublicAsync(id, token);
            return chunks.Count == 0 ? TypedResults.NotFound() : TypedResults.Ok(chunks);
        });
        routes.MapGet("/chunks/{id}", async Task<IResult> (string id, IMcpKnowledgeReader reader, CancellationToken token) =>
        {
            if (!ValidId(id, 128))
                return TypedResults.BadRequest();
            var chunk = await reader.FetchPublicChunkAsync(new GetChunkInput(id), token);
            return chunk is null ? TypedResults.NotFound() : TypedResults.Ok(chunk.Chunk);
        });
    }

    private static bool ValidId(string id, int maxLength) => id.Length > 0 && id.Length <= maxLength &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
