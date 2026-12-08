using System.ClientModel;
using System.ClientModel.Primitives;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OllamaSharp;
using OllamaSharp.Models;
using OpenAI;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Infrastructure.Configuration;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Observability;
using RAGNavigator.Knowledge.Search.Postgres;

namespace RAGNavigator.Infrastructure.AI;

internal static class ModelServices
{
    internal const string Reasoning = "chat-reasoning";
    internal const string Fast = "chat-fast";
    internal const string Embeddings = "embeddings";
    private const string OllamaClient = "ollama";
    private const string AzureClient = "azure-openai";
    private const string AzureOpenAIScope = "https://cognitiveservices.azure.com/.default";

    internal static void AddOllamaModels(this IServiceCollection services, IConfiguration configuration)
    {
        var endpoint = new Uri(configuration["OLLAMA_ENDPOINT"] ?? "http://127.0.0.1:11434");
        if (!endpoint.IsLoopback || endpoint.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("OLLAMA_ENDPOINT must be an HTTP(S) loopback address.");

        services.AddHttpClient(OllamaClient, client =>
        {
            client.BaseAddress = endpoint;
            client.Timeout = TimeSpan.FromMinutes(3);
        }).RemoveAllResilienceHandlers();

        var profile = PostgresEmbeddingProfile.FromConfiguration(configuration);
        services.AddModels(
            sp => CreateOllamaChat(sp, configuration["MODEL_CHAT_REASONING"] ?? "qwen3:4b"),
            sp => CreateOllamaChat(sp, configuration["MODEL_CHAT_FAST"] ?? "qwen3:4b"),
            sp => CreateOllamaClient(sp, profile.Model),
            _ => profile.Dimensions, nativeDimensions: 1024);
    }

    internal static void AddAzureModels(this IServiceCollection services)
    {
        services.TryAddSingleton<TokenCredential, DefaultAzureCredential>();
        services.AddHttpClient(AzureClient).RemoveAllResilienceHandlers();
        services.AddSingleton(sp =>
        {
            var azure = sp.GetRequiredService<IOptions<AzureOpenAIOptions>>().Value;
            var options = new OpenAIClientOptions
            {
                Endpoint = new Uri(new Uri(azure.Endpoint), "/openai/v1/"),
                Transport = new HttpClientPipelineTransport(
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient(AzureClient))
            };

            return string.IsNullOrEmpty(azure.ApiKey)
                ? new OpenAIClient(new BearerTokenPolicy(sp.GetRequiredService<TokenCredential>(), AzureOpenAIScope), options)
                : new OpenAIClient(new ApiKeyCredential(azure.ApiKey), options);
        });

        services.AddModels(
            sp => GetAzureChat(sp, AzureOptions(sp).ChatDeployment),
            sp => GetAzureChat(sp, AzureOptions(sp).FastChatDeployment ?? AzureOptions(sp).ChatDeployment),
            sp => sp.GetRequiredService<OpenAIClient>()
                .GetEmbeddingClient(AzureOptions(sp).EmbeddingDeployment).AsIEmbeddingGenerator(),
            sp => AzureOptions(sp).EmbeddingDimensions,
            requestDimensions: sp => AzureOptions(sp).EmbeddingModel.StartsWith("text-embedding-3-", StringComparison.Ordinal));
    }

    private static void AddModels(
        this IServiceCollection services,
        Func<IServiceProvider, IChatClient> reasoning,
        Func<IServiceProvider, IChatClient> fast,
        Func<IServiceProvider, IEmbeddingGenerator<string, Embedding<float>>> embeddings,
        Func<IServiceProvider, int> dimensions, int? nativeDimensions = null, Func<IServiceProvider, bool>? requestDimensions = null)
    {
        // The middleware's Trace level can include prompt and response content.
        services.AddLogging(logging => logging.AddFilter("Microsoft.Extensions.AI.Logging", LogLevel.Debug));
        services.AddKeyedChatClient(Reasoning, reasoning).UseOpenTelemetry(sourceName: RagTelemetry.ModelSourceName).UseLogging();
        services.AddKeyedChatClient(Fast, fast).UseOpenTelemetry(sourceName: RagTelemetry.ModelSourceName).UseLogging();
        services.AddKeyedEmbeddingGenerator(Embeddings, embeddings).UseOpenTelemetry(sourceName: RagTelemetry.ModelSourceName).UseLogging();
        services.TryAddSingleton<IChatCompletionService, ModelChatService>();
        services.TryAddSingleton<IEmbeddingService>(sp => new ModelEmbeddingService(
            sp.GetRequiredKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(Embeddings), dimensions(sp), nativeDimensions, requestDimensions?.Invoke(sp) == true));
    }

    private static OllamaApiClient CreateOllamaClient(IServiceProvider services, string model) =>
        new(services.GetRequiredService<IHttpClientFactory>().CreateClient(OllamaClient), model);

    private static IChatClient CreateOllamaChat(IServiceProvider services, string model) =>
        new ChatClientBuilder(CreateOllamaClient(services, model))
            .ConfigureOptions(options => options.AddOllamaOption(OllamaOption.NumCtx, 8192))
            .Build();

    private static AzureOpenAIOptions AzureOptions(IServiceProvider services) =>
        services.GetRequiredService<IOptions<AzureOpenAIOptions>>().Value;

    private static IChatClient GetAzureChat(IServiceProvider services, string deployment) =>
        services.GetRequiredService<OpenAIClient>().GetChatClient(deployment).AsIChatClient();
}
