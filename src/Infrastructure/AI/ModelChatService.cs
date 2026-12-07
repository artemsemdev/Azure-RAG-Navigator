using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using RAGNavigator.Application.Interfaces;

namespace RAGNavigator.Infrastructure.AI;

internal sealed class ModelChatService(
    [FromKeyedServices(ModelServices.Reasoning)] IChatClient client) : IChatCompletionService
{
    public async Task<string> GenerateAnswerAsync(
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken = default)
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

        return string.IsNullOrEmpty(response.Text)
            ? "The model was unable to generate a response. This may be due to content filtering. Please try rephrasing your question."
            : response.Text;
    }
}
