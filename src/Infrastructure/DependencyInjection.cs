using Microsoft.Extensions.AI;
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
using RAGNavigator.Knowledge.Services.Chunking;

namespace RAGNavigator.Infrastructure;

public static class DependencyInjection
{
    public static void AddOfflineServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOfflineKnowledge();
        if (configuration.GetValue<bool>("Features:ContextualRetrieval"))
            services.AddSingleton<IChunkContextGenerator, OfflineChunkContextGenerator>();
        services.AddSingleton<IChatCompletionService, OfflineChatService>();
        services.AddBaseline(configuration);
    }

    public static void AddLocalModelServices(
        this IServiceCollection services, IConfiguration configuration, bool ownsIngestion = true)
    {
        services.AddOllamaModels(configuration);
        if (configuration.GetConnectionString("knowledge") is { Length: > 0 } connectionString)
        {
            services.AddSingleton(PostgresRetrievalOptions.FromConfiguration(configuration));
            services.AddPostgresKnowledge(connectionString, ownsIngestion, PostgresEmbeddingProfile.FromConfiguration(configuration),
                configuration.GetValue("Postgres:HnswEfSearch", 100));
            if (ownsIngestion)
            {
                services.AddConfiguredChunker(configuration);
                if (configuration.GetValue<bool>("Features:ContextualRetrieval"))
                {
                    services.AddSingleton<IChunkContextGenerator>(sp => new ModelChunkContextGenerator(
                        sp.GetRequiredKeyedService<IChatClient>(ModelServices.Fast),
                        configuration["MODEL_CHAT_FAST"] ?? "qwen3:4b"));
                    services.AddSingleton<IChunkContextCache, PostgresChunkContextCache>();
                }
            }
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
                o => o.EmbeddingDimensions == configuration.GetValue("AzureSearch:VectorDimensions", SearchIndexDocument.ContentVectorDimensions),
                "AzureOpenAI:EmbeddingDimensions must match AzureSearch:VectorDimensions.")
            .Validate(o => o.EmbeddingModel switch
            {
                "text-embedding-3-large" => o.EmbeddingDimensions <= 3072,
                "text-embedding-3-small" => o.EmbeddingDimensions <= 1536,
                "text-embedding-ada-002" => o.EmbeddingDimensions == 1536,
                _ => false,
            }, "Set a supported Azure embedding model and dimensions.")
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

    private static void AddConfiguredChunker(this IServiceCollection services, IConfiguration configuration)
    {
        switch (configuration["Chunking:Strategy"])
        {
            case null or "v1-heading-chars":
                break;
            case StructureTokenChunker.Strategy:
                var path = configuration["Chunking:TokenizerPath"]
                    ?? throw new InvalidOperationException("Set Chunking:TokenizerPath to the pinned Qwen3 tokenizer JSON.");
                services.AddSingleton<IDocumentChunker>(_ => new StructureTokenChunker(QwenChunkTokenizer.Load(path),
                    configuration.GetValue("Chunking:TargetTokens", 400), configuration.GetValue("Chunking:OverlapTokens", 50)));
                break;
            default:
                throw new InvalidOperationException("Unknown Chunking:Strategy.");
        }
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
