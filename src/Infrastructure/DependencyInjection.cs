using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RAGNavigator.Application.Configuration;
using RAGNavigator.Application.Services;
using RAGNavigator.Infrastructure.AI;
using RAGNavigator.Infrastructure.Configuration;
using RAGNavigator.Knowledge;
using RAGNavigator.Knowledge.Search;

namespace RAGNavigator.Infrastructure;

public static class DependencyInjection
{
    public static void AddLocalModelServices(this IServiceCollection services, IConfiguration configuration) =>
        services.AddOllamaModels(configuration);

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

        services.AddOptions<RagOptions>()
            .Bind(configuration.GetSection(RagOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RagOptions>>().Value);

        services.AddAzureModels();

        services.AddAzureSearchKnowledge(configuration);
        services.AddSingleton<BaselineRagPipeline>();

        return services;
    }
}
