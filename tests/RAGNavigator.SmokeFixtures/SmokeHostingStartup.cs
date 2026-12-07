using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RAGNavigator.Application.Configuration;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Application.Services;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.SmokeFixtures;

[assembly: HostingStartup(typeof(SmokeHostingStartup))]

namespace RAGNavigator.SmokeFixtures;

public sealed class SmokeHostingStartup : IHostingStartup
{
    public const string Answer = "The SLA is 99.9% [S1].";

    public void Configure(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<RagOptions>();
            services.AddSingleton<BaselineRagPipeline>();
            services.AddSingleton<IChatCompletionService, SmokeModels>();
            services.AddSingleton<IEmbeddingService, SmokeModels>();
            services.AddSingleton<IRetrievalService, SmokeRetrieval>();
        });
    }

    private sealed class SmokeModels : IChatCompletionService, IEmbeddingService
    {
        private static readonly ReadOnlyMemory<float> Vector = CreateEmbedding();

        private static float[] CreateEmbedding()
        {
            var vector = new float[1024];
            vector[0] = 1;
            return vector;
        }

        public Task<string> GenerateAnswerAsync(
            string systemPrompt, string userPrompt, CancellationToken cancellationToken) =>
            Task.FromResult(Answer);

        public Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult(Vector);

        public Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
            IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(_ => Vector).ToArray());
    }

    private sealed class SmokeRetrieval : IRetrievalService
    {
        public Task<IReadOnlyList<RetrievalResult>> SearchAsync(
            string query, ReadOnlyMemory<float> embedding, int topK, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RetrievalResult>>(
            [
                new()
                {
                    Chunk = new DocumentChunk
                    {
                        ChunkId = "smoke-sla-0",
                        DocumentId = "smoke-sla",
                        DocumentTitle = "Smoke SLA",
                        FileName = "smoke-sla.md",
                        Section = "Availability",
                        ChunkIndex = 0,
                        Content = "The SLA is 99.9%."
                    },
                    Score = 0.9
                }
            ]);
    }
}
