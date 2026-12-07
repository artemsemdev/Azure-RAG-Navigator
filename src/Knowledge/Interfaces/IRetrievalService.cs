using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IRetrievalService
{
    Task<IReadOnlyList<RetrievalResult>> SearchAsync(
        string query,
        ReadOnlyMemory<float> queryEmbedding,
        int topK = 5,
        CancellationToken cancellationToken = default);
}
