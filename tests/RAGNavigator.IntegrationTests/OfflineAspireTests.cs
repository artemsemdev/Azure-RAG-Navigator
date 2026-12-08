extern alias AspireAppHost;

using System.Net;
using System.Net.Http.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using ModelContextProtocol.Client;
using RAGNavigator.Application.Models;
using RAGNavigator.Tests.Evaluation;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class OfflineAspireTests
{
    [Fact]
    public async Task OfflineAppHostRetrievesGoldenSourcesWithoutContainersOrSecrets()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;

        var builder = await DistributedApplicationTestingBuilder.CreateAsync<AspireAppHost::Program>(
            ["--RAGNAV_MODE=offline", "--Features:ContextualRetrieval=true"], (options, _) => options.DisableDashboard = true, token);
        Assert.Empty(builder.Resources.OfType<ContainerResource>());
        Assert.Empty(builder.Resources.OfType<ParameterResource>());

        await using var application = await builder.BuildAsync(token);
        await application.StartAsync(token);
        await application.ResourceNotifications.WaitForResourceHealthyAsync("web", token);
        await application.ResourceNotifications.WaitForResourceHealthyAsync("knowledge-service", token);

        await application.ResourceNotifications.WaitForResourceHealthyAsync("agent", token);
        using var agent = application.CreateHttpClient("agent");
        using var health = await agent.GetAsync("/health", token);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var web = application.CreateHttpClient("web");
        using var response = await web.PostAsJsonAsync("/api/chat", new { question = GoldenQuestionCatalog.All[0].Question }, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var chat = await response.Content.ReadFromJsonAsync<ChatResponse>(token);
        Assert.NotNull(chat);
        Assert.Equal("offline", chat.Mode);
        Assert.Contains("Offline demo response", chat.Answer, StringComparison.Ordinal);

        using var knowledge = application.CreateHttpClient("knowledge-service");
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(knowledge.BaseAddress!, "mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, knowledge);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: token);
        foreach (var question in GoldenQuestionCatalog.All)
        {
            var result = await client.CallToolAsync("search_knowledge_base", new Dictionary<string, object?>
            {
                ["query"] = question.Question,
                ["top"] = 5,
            }, cancellationToken: token);

            Assert.False(result.IsError ?? false);
            var contents = Assert.IsType<System.Text.Json.JsonElement>(result.StructuredContent);
            var files = contents.GetProperty("results").EnumerateArray().Select(item => item.GetProperty("fileName").GetString()).ToArray();
            Assert.All(question.ExpectedSourceFiles, expected =>
                Assert.True(files.Contains(expected, StringComparer.OrdinalIgnoreCase), $"{question.Id}: {string.Join(", ", files)}"));
        }
    }
}
