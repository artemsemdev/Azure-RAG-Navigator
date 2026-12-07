using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IRetrievalBackend
{
    Task<RetrievalPage> RetrieveAsync(RetrievalQuery query, CancellationToken cancellationToken = default);
}
