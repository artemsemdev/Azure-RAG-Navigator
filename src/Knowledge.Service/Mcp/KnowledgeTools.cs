using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using RAGNavigator.Application.Services;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Search.Postgres;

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

        var embeddingText = query;
        if (input.EmbeddingQuery is { } alternative)
        {
            var screened = InputSanitizer.Sanitize(alternative);
            if (screened.IsSuspicious || screened.SanitizedInput.Length == 0 || alternative.Any(char.IsControl) ||
                !string.Equals(alternative.Trim(), screened.SanitizedInput, StringComparison.Ordinal))
            {
                throw new McpToolInputException();
            }

            embeddingText = screened.SanitizedInput;
        }

        var embeddings = services.GetRequiredService<IEmbeddingService>();
        var backend = services.GetRequiredService<IRetrievalBackend>();

        var embedding = await embeddings.GenerateEmbeddingAsync(embeddingText, token);
        var page = await backend.RetrieveAsync(new RetrievalQuery(query, embedding, input.MetadataTop ?? input.Top ?? 8)
        {
            DocTypes = RetrievalContractMapping.ExpandContractDocTypes(input.Filters?.DocTypes),
            SourceIds = input.Filters?.SourceIds ?? [],
            IncludeSuperseded = input.Filters?.IncludeSuperseded ?? false,
        }, token);
        var indexVersion = services.GetService<PostgresEmbeddingProfile>()?.Id ??
            (services.GetRequiredService<IConfiguration>()["RAGNAV_MODE"] == "offline"
                ? "offline-bm25.md-sections-v1"
                : PostgresEmbeddingProfile.Default.Id);
        var hits = page.Results.Select(hit =>
            hit.ToChunkHit(hit.Chunk.DocType, RetrievalContractMapping.GetSectionPath(hit.Chunk)));
        if (input.MetadataTop is not null)
            hits = hits.Select(hit => hit with { Content = string.Empty, Caption = null });
        return new SearchKnowledgeBaseOutput(hits.ToArray(), indexVersion, page.CandidateCount);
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
