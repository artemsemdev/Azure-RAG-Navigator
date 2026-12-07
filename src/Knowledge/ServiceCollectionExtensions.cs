using Azure;
using Azure.Identity;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RAGNavigator.Knowledge.Configuration;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Search;
using RAGNavigator.Knowledge.Services;

namespace RAGNavigator.Knowledge;

public static class ServiceCollectionExtensions
{
    public static void AddAzureSearchKnowledge(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AzureSearchOptions>()
            .Bind(configuration.GetSection(AzureSearchOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Azure AI Search target clients (ADR-010).
        services.AddSingleton<SearchIndexClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AzureSearchOptions>>().Value;
            var endpoint = new Uri(options.Endpoint);

            if (!string.IsNullOrEmpty(options.ApiKey))
                return new SearchIndexClient(endpoint, new AzureKeyCredential(options.ApiKey));

            return new SearchIndexClient(endpoint, new DefaultAzureCredential());
        });

        services.AddSingleton<SearchClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AzureSearchOptions>>().Value;
            var endpoint = new Uri(options.Endpoint);

            if (!string.IsNullOrEmpty(options.ApiKey))
                return new SearchClient(endpoint, options.IndexName, new AzureKeyCredential(options.ApiKey));

            return new SearchClient(endpoint, options.IndexName, new DefaultAzureCredential());
        });

        services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
        services.AddSingleton<ISearchIndexService, AzureSearchIndexService>();
        services.AddSingleton<AzureSearchRetrievalService>();
        services.AddSingleton<IRetrievalBackend>(sp => sp.GetRequiredService<AzureSearchRetrievalService>());
        services.AddSingleton<IRetrievalService>(sp => sp.GetRequiredService<AzureSearchRetrievalService>());

        services.AddSingleton<DocumentProcessor>();
    }
}
