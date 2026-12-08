using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using RAGNavigator.Application.Interfaces;
using RAGNavigator.Contracts;

namespace RAGNavigator.Infrastructure.AI;

internal sealed class ModelChatService(
    [FromKeyedServices(ModelServices.Reasoning)] IChatClient client) : IUsageReportingChatService
{
    public async Task<string> GenerateAnswerAsync(
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken = default) =>
        (await GenerateWithUsageAsync(systemPrompt, userPrompt, cancellationToken)).Answer;

    public async Task<(string Answer, Usage Usage)> GenerateWithUsageAsync(
        string systemPrompt, string userPrompt, CancellationToken cancellationToken)
    {
        ChatMessage[] messages =
        [
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User, userPrompt)
        ];

        var response = await client.GetResponseAsync(messages, new ChatOptions
        {
            Temperature = 0.1f,
            MaxOutputTokens = 2048
        }, cancellationToken);

        var answer = string.IsNullOrEmpty(response.Text)
            ? "The model was unable to generate a response. This may be due to content filtering. Please try rephrasing your question."
            : response.Text;
        return (answer, UsageMapping.ToSingleCall(response.Usage));
    }
}
