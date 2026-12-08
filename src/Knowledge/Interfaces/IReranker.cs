using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IReranker
{
    Task<IReadOnlyList<double>> ScoreAsync(
        string query, IReadOnlyList<RetrievalResult> candidates, CancellationToken cancellationToken);
}
