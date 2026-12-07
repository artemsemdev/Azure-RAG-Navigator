using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Infrastructure;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Observability;
using Xunit;

namespace RAGNavigator.Tests;

public class ModelProviderTests(ITestOutputHelper output)
{
    [Fact]
    public async Task AzureModels_UseConfiguredDeploymentsAndEntraAuthentication()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureOpenAI:Endpoint"] = "https://example.invalid",
            ["AzureOpenAI:ChatDeployment"] = "reasoning-deployment",
            ["AzureOpenAI:FastChatDeployment"] = "fast-deployment",
            ["AzureOpenAI:EmbeddingDeployment"] = "embedding-deployment",
            ["AzureSearch:Endpoint"] = "https://example.invalid"
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<TokenCredential, ModelTokenCredential>();
        services.AddRAGNavigatorServices(config);
        var calls = new List<(string Path, string Model)>();
        services.AddHttpClient("azure-openai").ConfigurePrimaryHttpMessageHandler(() =>
            new ModelTransport((request, json) =>
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
                var model = json.GetProperty("model").GetString()!;
                calls.Add((request.RequestUri!.AbsolutePath, model));
                return model == "embedding-deployment"
                    ? JsonContent.Create(new { data = new[] { new { index = 0, embedding = new float[1536] } } })
                    : JsonContent.Create(new
                    {
                        id = "test-completion",
                        model,
                        choices = new[]
                        {
                            new { index = 0, message = new { role = "assistant", content = "Mock answer" }, finish_reason = "stop" }
                        }
                    });
            }));

        await using var provider = services.BuildServiceProvider();
        Assert.Equal("Mock answer", await provider.GetRequiredService<IChatCompletionService>()
            .GenerateAnswerAsync("System prompt", "Question"));
        var fast = provider.GetRequiredKeyedService<IChatClient>("chat-fast");
        Assert.Equal("Mock answer", (await fast.GetResponseAsync("Question")).Text);
        var vector = await provider.GetRequiredService<IEmbeddingService>().GenerateEmbeddingAsync("Text");
        Assert.Equal(1536, vector.Length);
        Assert.Equal([
            ("/openai/v1/chat/completions", "reasoning-deployment"),
            ("/openai/v1/chat/completions", "fast-deployment"),
            ("/openai/v1/embeddings", "embedding-deployment")
        ], calls);
    }

    [Fact]
    public async Task OllamaEmbeddings_RejectUnexpectedVectorSize()
    {
        var services = new ServiceCollection();
        services.AddLocalModelServices(new ConfigurationBuilder().Build());
        services.AddHttpClient("ollama").ConfigurePrimaryHttpMessageHandler(() =>
            new ModelTransport((_, _) => JsonContent.Create(new { embeddings = new[] { new[] { 1f, 0f } } })));

        await using var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<IEmbeddingService>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.GenerateEmbeddingAsync("Text"));

        Assert.Contains("expected 1024", error.Message);
    }

    [Fact(SkipUnless = nameof(RunOllama), Skip = "Set RAG_NAVIGATOR_RUN_OLLAMA_SMOKE=1 to use local Ollama.")]
    [Trait("Category", "LocalModel")]
    public async Task Ollama_EmitsGenAiSpansForChatAndEmbeddings()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var services = new ServiceCollection();
        services.AddLocalModelServices(configuration);
        var spans = new List<Activity>();
        var telemetry = services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddSource(RagTelemetry.ModelSourceName).AddInMemoryExporter(spans))
            .WithMetrics(metrics => metrics.AddMeter(RagTelemetry.ModelSourceName));
        if (configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] is not null)
            telemetry.UseOtlpExporter();

        await using var provider = services.BuildServiceProvider();
        var tracer = provider.GetRequiredService<TracerProvider>();
        var answer = await provider.GetRequiredService<IChatCompletionService>()
            .GenerateAnswerAsync("Answer in one short sentence.", "What is 2 + 2?");
        var vector = await provider.GetRequiredService<IEmbeddingService>().GenerateEmbeddingAsync("RAG Navigator");

        Assert.Contains("4", answer);
        Assert.Equal(1024, vector.Length);
        Assert.True(tracer.ForceFlush());
        Assert.True(provider.GetRequiredService<MeterProvider>().ForceFlush());
        var chat = Assert.Single(spans, span => span.GetTagItem("gen_ai.operation.name") is "chat");
        Assert.True(chat.GetTagItem("gen_ai.usage.input_tokens") is > 0);
        Assert.Contains(spans, span => span.GetTagItem("gen_ai.operation.name") is "embeddings");
        output.WriteLine(
            $"Chat tokens: {chat.GetTagItem("gen_ai.usage.input_tokens")} input, " +
            $"{chat.GetTagItem("gen_ai.usage.output_tokens")} output. Embedding: {vector.Length} dimensions.");
    }

    public static bool RunOllama => Environment.GetEnvironmentVariable("RAG_NAVIGATOR_RUN_OLLAMA_SMOKE") == "1";

    private sealed class ModelTokenCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Assert.Equal(["https://cognitiveservices.azure.com/.default"], requestContext.Scopes);
            return new AccessToken("test-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(
            TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class ModelTransport(Func<HttpRequestMessage, JsonElement, JsonContent> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var requestJson = await JsonDocument.ParseAsync(
                await request.Content!.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = respond(request, requestJson.RootElement) };
        }
    }
}
