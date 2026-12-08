using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using RAGNavigator.Application.Services;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Service.Mcp;

internal static class KnowledgeTools
{
    public static void AddKnowledgeTools(this IServiceCollection services)
    {
        services.AddMcpServer().WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless);
        services.AddSingleton<McpServerTool>(provider =>
            new ContractTool<SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput>(provider, "search_knowledge_base", (input, token) =>
                SearchAsync(input, provider, token)));
        services.AddSingleton<McpServerTool>(provider =>
            new ContractTool<GetChunkInput, GetChunkOutput>(provider, "get_chunk", (input, token) =>
                provider.GetRequiredService<IMcpKnowledgeReader>().FetchPublicChunkAsync(input, token)));
        services.AddSingleton<McpServerTool>(provider =>
            new ContractTool<ListDocumentsInput, ListDocumentsOutput>(provider, "list_documents", (input, token) =>
                ListAsync(input, provider.GetRequiredService<IMcpKnowledgeReader>(), token)));
    }

    private static async Task<SearchKnowledgeBaseOutput?> SearchAsync(
        SearchKnowledgeBaseInput input, IServiceProvider services, CancellationToken token)
    {
        var query = InputSanitizer.Sanitize(input.Query).SanitizedInput;
        if (query.Length == 0 || input.Query.Any(char.IsControl) ||
            !string.Equals(input.Query.Trim(), query, StringComparison.Ordinal))
        {
            throw new McpToolInputException();
        }

        var embeddings = services.GetRequiredService<IEmbeddingService>();
        var backend = services.GetRequiredService<IRetrievalBackend>();

        var embedding = await embeddings.GenerateEmbeddingAsync(query, token);
        var page = await backend.RetrieveAsync(new RetrievalQuery(query, embedding, input.Top ?? 8)
        {
            DocTypes = RetrievalContractMapping.ExpandContractDocTypes(input.Filters?.DocTypes),
            SourceIds = input.Filters?.SourceIds ?? [],
            IncludeSuperseded = input.Filters?.IncludeSuperseded ?? false,
        }, token);
        var config = services.GetRequiredService<IConfiguration>();
        var model = config["MODEL_EMBEDDINGS"] ?? "qwen3-embedding:0.6b";
        var strategy = page.Results.Count > 0
            ? page.Results[0].Chunk.ChunkingStrategy
            : config["Chunking:Strategy"] ?? "v1-heading-chars";
        var indexVersion = config["RAGNAV_MODE"] == "offline" ? "offline-bm25.md-sections-v1" : $"{model}.{strategy}";
        return new SearchKnowledgeBaseOutput(page.Results.Select(hit =>
            hit.ToChunkHit(hit.Chunk.DocType, RetrievalContractMapping.GetSectionPath(hit.Chunk)))
            .ToArray(), indexVersion, page.CandidateCount);
    }

    private static async Task<ListDocumentsOutput?> ListAsync(
        ListDocumentsInput input, IMcpKnowledgeReader reader, CancellationToken cancellationToken)
    {
        var after = string.Empty;
        if (input.Cursor is not null)
        {
            try
            {
                after = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(input.Cursor));
            }
            catch (FormatException)
            {
                return null;
            }

            if (after.Length is < 1 or > 64 || after.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                return null;
        }

        var page = await reader.ListPublicDocumentsAsync(RetrievalContractMapping.ExpandContractDocTypes(input.DocTypes), input.Limit ?? 50, after, cancellationToken);
        return page.NextCursor is { } next
            ? page with { NextCursor = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(next)) }
            : page;
    }
}
