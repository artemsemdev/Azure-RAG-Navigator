using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IChunkContextGenerator
{
    string PromptVersion { get; }
    Task<GeneratedChunkContext> GenerateAsync(string document, DocumentChunk chunk, CancellationToken cancellationToken);
}

public sealed record GeneratedChunkContext(string Text, int ModelCalls = 0, long InputTokens = 0, long OutputTokens = 0);
