using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RAGNavigator.Application.Configuration;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Application.Services;
using RAGNavigator.Infrastructure.AI;
using RAGNavigator.Infrastructure.Configuration;
using RAGNavigator.Knowledge;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Search;
using RAGNavigator.Knowledge.Search.Postgres;
using RAGNavigator.Knowledge.Search.Offline;

namespace RAGNavigator.Infrastructure;

public static class DependencyInjection
{
    public static void AddOfflineServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOfflineKnowledge();
        services.AddSingleton<IChatCompletionService, OfflineChatService>();
        services.AddBaseline(configuration);
    }

    public static void AddLocalModelServices(
        this IServiceCollection services, IConfiguration configuration, bool ownsIngestion = true)
    {
        services.AddOllamaModels(configuration);
        if (configuration.GetConnectionString("knowledge") is { Length: > 0 } connectionString)
        {
            services.AddPostgresKnowledge(connectionString, ownsIngestion);
            services.AddBaseline(configuration);
            if (configuration.GetValue<bool>("Features:Reranker"))
            {
                var endpoint = new Uri(configuration["Reranker:Endpoint"] ?? "http://127.0.0.1:8082");
                if (!endpoint.IsLoopback || endpoint.Scheme is not ("http" or "https"))
                    throw new InvalidOperationException("Reranker:Endpoint must be an HTTP(S) loopback address.");

                services.AddHttpClient<IReranker, TeiReranker>(client => client.BaseAddress = endpoint);
            }

            services.AddRankedRetrieval<PostgresRetrievalBackend>(providerReranks: false);
        }
    }

    public static IServiceCollection AddRAGNavigatorServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Bind configuration sections
        services.AddOptions<AzureOpenAIOptions>()
            .Bind(configuration.GetSection(AzureOpenAIOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                o => o.EmbeddingDimensions == SearchIndexDocument.ContentVectorDimensions,
                $"AzureOpenAI:EmbeddingDimensions must be {SearchIndexDocument.ContentVectorDimensions} " +
                "to match the Azure AI Search ContentVector field.")
            .ValidateOnStart();

        services.AddBaseline(configuration);
        services.AddAzureModels();
        services.AddAzureSearchKnowledge(configuration);
        services.AddRankedRetrieval<AzureSearchRetrievalService>(providerReranks: true);

        return services;
    }

    private static void AddRankedRetrieval<T>(this IServiceCollection services, bool providerReranks)
        where T : class, IRetrievalBackend
    {
        services.AddSingleton(sp => new RankedRetrievalBackend(sp.GetRequiredService<T>(),
            sp.GetRequiredService<RagOptions>(), sp.GetService<IReranker>(), providerReranks));
        services.AddSingleton<IRetrievalBackend>(sp => sp.GetRequiredService<RankedRetrievalBackend>());
        services.TryAddSingleton<IRetrievalService>(sp => sp.GetRequiredService<RankedRetrievalBackend>());
    }

    private static void AddBaseline(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RagOptions>()
            .Bind(configuration.GetSection(RagOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(options => options.CandidatePoolSize >= options.TopK, "CandidatePoolSize must cover TopK.")
            .Validate(options => !configuration.GetValue<bool>("Features:Reranker") || options.MinimumRerankerScore <= 1,
                "The TEI reranker has a 0–1 score range.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RagOptions>>().Value);
        services.AddSingleton<BaselineRagPipeline>();
    }
}
