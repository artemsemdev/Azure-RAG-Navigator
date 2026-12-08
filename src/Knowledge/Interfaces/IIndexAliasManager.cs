namespace RAGNavigator.Knowledge.Interfaces;

public interface IIndexAliasManager
{
    Task<int> BuildAndSwapAsync(CancellationToken cancellationToken);
    Task<int?> RollbackAsync(CancellationToken cancellationToken);
}
