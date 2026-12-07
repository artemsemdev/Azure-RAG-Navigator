using Microsoft.Extensions.AI;
using RAGNavigator.Application.Interfaces;

namespace RAGNavigator.Infrastructure.AI;

internal sealed class ModelEmbeddingService(
    IEmbeddingGenerator<string, Embedding<float>> generator, int dimensions) : IEmbeddingService
{
    public async Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(
        string text, CancellationToken cancellationToken = default)
    {
        var embeddings = await GenerateEmbeddingsAsync([text], cancellationToken);
        return embeddings[0];
    }

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        if (texts.Count == 0)
            return [];

        var embeddings = await generator.GenerateAsync(texts, cancellationToken: cancellationToken);
        if (embeddings.Count != texts.Count)
            throw new InvalidOperationException("The embedding model returned an unexpected number of vectors.");

        var vectors = new ReadOnlyMemory<float>[embeddings.Count];
        for (var index = 0; index < embeddings.Count; index++)
        {
            var vector = embeddings[index].Vector;
            if (vector.Length != dimensions)
            {
                throw new InvalidOperationException(
                    $"The embedding model returned {vector.Length} dimensions; expected {dimensions}.");
            }

            vectors[index] = vector;
        }

        return vectors;
    }
}
