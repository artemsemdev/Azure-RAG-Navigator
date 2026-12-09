extern alias AspireAppHost;

using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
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
        var tokenParameter = Assert.Single(builder.Resources.OfType<ParameterResource>());
        Assert.Equal("agent-bff-token", tokenParameter.Name);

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

        await AssertAgentChatAsync(web, token);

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

    private static async Task AssertAgentChatAsync(HttpClient web, CancellationToken token)
    {
        using var browser = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = web.BaseAddress };
        using var created = await browser.PostAsync("/api/threads", null, token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var cookie = Assert.Single(created.Headers.GetValues("Set-Cookie")).Split(';')[0];
        var thread = await created.Content.ReadFromJsonAsync<JsonElement>(token);
        var id = thread.GetProperty("threadId").GetGuid();

        using var anonymous = await browser.GetAsync($"/api/threads/{id}", token);
        Assert.Equal(HttpStatusCode.NotFound, anonymous.StatusCode);
        browser.DefaultRequestHeaders.Add("Cookie", cookie);
        using var list = await browser.GetFromJsonAsync<JsonDocument>("/api/threads", token);
        Assert.Equal(id, list!.RootElement[0].GetProperty("threadId").GetGuid());

        var question = GoldenQuestionCatalog.All[0].Question;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/threads/{id}/messages/stream")
        {
            Content = JsonContent.Create(new { question })
        };
        using var response = await browser.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = new List<SseItem<string>>();
        await foreach (var item in SseParser.Create(await response.Content.ReadAsStreamAsync(token)).EnumerateAsync(token))
            events.Add(item);
        Assert.Equal("run.started", events[0].EventType);
        Assert.Contains(events, item => item.EventType == "token");
        Assert.Equal("run.completed", events[^1].EventType);
        for (var index = 0; index < events.Count; index++)
        {
            using var envelope = JsonDocument.Parse(events[index].Data);
            Assert.Equal(index, envelope.RootElement.GetProperty("seq").GetInt32());
            Assert.Equal(index.ToString(System.Globalization.CultureInfo.InvariantCulture), events[index].EventId);
        }

        using var crossSite = new HttpRequestMessage(HttpMethod.Post, "/api/threads");
        crossSite.Headers.Add("Origin", "https://example.invalid");
        using var rejected = await browser.SendAsync(crossSite, token);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
    }
}
