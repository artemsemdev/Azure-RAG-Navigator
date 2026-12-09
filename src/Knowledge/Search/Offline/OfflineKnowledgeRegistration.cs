using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Services;

namespace RAGNavigator.Knowledge.Search.Offline;

public static class OfflineKnowledgeRegistration
{
    public static void AddOfflineKnowledge(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
        services.AddSingleton<DocumentFolderResolver>();
        services.AddSingleton<OfflineKnowledgeIndex>();
        services.AddHostedService(sp => sp.GetRequiredService<OfflineKnowledgeIndex>());
        services.AddSingleton<ISearchIndexService>(sp => sp.GetRequiredService<OfflineKnowledgeIndex>());
        services.AddSingleton<IRetrievalBackend>(sp => sp.GetRequiredService<OfflineKnowledgeIndex>());
        services.AddSingleton<IRetrievalService>(sp => sp.GetRequiredService<OfflineKnowledgeIndex>());
        services.AddSingleton<IMcpKnowledgeReader>(sp => sp.GetRequiredService<OfflineKnowledgeIndex>());
        services.AddSingleton<IDocumentChunkReader>(sp => sp.GetRequiredService<OfflineKnowledgeIndex>());
        services.AddSingleton<IEmbeddingService, OfflineEmbeddings>();
    }

    internal sealed class OfflineEmbeddings : IEmbeddingService
    {
        public Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(Embed(text));

        public Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
            IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(Embed).ToArray());

        internal static ReadOnlyMemory<float> Embed(string text)
        {
            var vector = new float[1024];
            foreach (var position in OfflineKnowledgeIndex.Terms(text).Select(Position))
                vector[position] += 1;

            return vector;
        }

        private static int Position(string term)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(term));
            return (hash[0] << 2) | (hash[1] & 3);
        }
    }
}
