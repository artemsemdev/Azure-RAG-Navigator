using RAGNavigator.Application.Interfaces;

namespace RAGNavigator.Infrastructure.AI;

internal sealed class OfflineChatService : IChatCompletionService
{
    public Task<string> GenerateAnswerAsync(
        string systemPrompt, string userPrompt, CancellationToken cancellationToken = default) =>
        Task.FromResult("Offline demo response. The retrieved documents contain the matching material [S1].");
}
