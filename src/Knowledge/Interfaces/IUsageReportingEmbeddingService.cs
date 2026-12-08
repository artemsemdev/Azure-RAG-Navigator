using RAGNavigator.Contracts;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IUsageReportingEmbeddingService : IEmbeddingService
{
    Task<(ReadOnlyMemory<float> Vector, Usage Usage)> EmbedQueryWithUsageAsync(string text, CancellationToken cancellationToken);
}
