using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RAGNavigator.Application.Configuration;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Application.Services;
using RAGNavigator.Infrastructure.AI;
using RAGNavigator.Infrastructure.Configuration;
using RAGNavigator.Knowledge;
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

        return services;
    }

    private static void AddBaseline(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RagOptions>()
            .Bind(configuration.GetSection(RagOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RagOptions>>().Value);
        services.AddSingleton<BaselineRagPipeline>();
    }
}
