using Microsoft.Extensions.AI;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Contracts;

namespace RAGNavigator.Infrastructure.AI;

internal sealed class ModelEmbeddingService(
    IEmbeddingGenerator<string, Embedding<float>> generator, int dimensions, int? nativeDimensions = null, bool requestDimensions = false) : IUsageReportingEmbeddingService
{
    public async Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(
        string text, CancellationToken cancellationToken = default) =>
        (await EmbedQueryWithUsageAsync(text, cancellationToken)).Vector;

    public async Task<(ReadOnlyMemory<float> Vector, Usage Usage)> EmbedQueryWithUsageAsync(
        string text, CancellationToken cancellationToken)
    {
        var (vectors, usage) = await GenerateAsync([text], cancellationToken);
        return (vectors[0], UsageMapping.ToSingleCall(usage));
    }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        (await GenerateAsync(texts, cancellationToken)).Vectors;

    private async Task<(IReadOnlyList<ReadOnlyMemory<float>> Vectors, UsageDetails? Usage)> GenerateAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
            return ([], null);

        var options = requestDimensions ? new EmbeddingGenerationOptions { Dimensions = dimensions } : null;
        var embeddings = await generator.GenerateAsync(texts, options, cancellationToken);
        if (embeddings.Count != texts.Count)
            throw new InvalidOperationException("The embedding model returned an unexpected number of vectors.");

        var vectors = new ReadOnlyMemory<float>[embeddings.Count];
        for (var index = 0; index < embeddings.Count; index++)
        {
            var vector = embeddings[index].Vector;
            if (vector.Length != (nativeDimensions ?? dimensions))
            {
                throw new InvalidOperationException(
                    $"The embedding model returned {vector.Length} dimensions; expected {nativeDimensions ?? dimensions}.");
            }

            vectors[index] = vector[..dimensions];
        }

        return (vectors, embeddings.Usage);
    }
}
