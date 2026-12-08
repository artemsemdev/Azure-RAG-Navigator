using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Infrastructure.AI;

internal sealed class OfflineChunkContextGenerator : IChunkContextGenerator
{
    public string PromptVersion => "offline-context-v1";

    public Task<GeneratedChunkContext> GenerateAsync(string document, DocumentChunk chunk, CancellationToken cancellationToken) =>
        Task.FromResult(new GeneratedChunkContext($"This passage is from {chunk.DocumentTitle}, section {chunk.Section}."));
}
