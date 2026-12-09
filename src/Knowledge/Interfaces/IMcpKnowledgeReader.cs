using RAGNavigator.Contracts;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IMcpKnowledgeReader
{
    Task<GetChunkOutput?> FetchChunkAsync(GetChunkInput request, CancellationToken cancellationToken, IReadOnlyList<string>? callerGroups = null);
    Task<ListDocumentsOutput> ListDocumentsAsync(
        IReadOnlyList<string> docTypes, int limit, string afterSourceId, CancellationToken cancellationToken, string? query = null, IReadOnlyList<string>? callerGroups = null);
}
