using RAGNavigator.Contracts;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IMcpKnowledgeReader
{
    Task<GetChunkOutput?> FetchPublicChunkAsync(GetChunkInput request, CancellationToken cancellationToken);
    Task<ListDocumentsOutput> ListPublicDocumentsAsync(
        IReadOnlyList<string> docTypes, int limit, string afterSourceId, CancellationToken cancellationToken, string? query = null);
}
