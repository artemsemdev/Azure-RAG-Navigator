using RAGNavigator.Contracts;

namespace RAGNavigator.Application.Interfaces;

public interface IUsageReportingChatService : IChatCompletionService
{
    Task<(string Answer, Usage Usage)> GenerateWithUsageAsync(
        string systemPrompt, string userPrompt, CancellationToken cancellationToken);
}
