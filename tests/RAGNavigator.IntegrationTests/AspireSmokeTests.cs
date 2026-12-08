extern alias AspireAppHost;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Json.Schema;
using ModelContextProtocol.Client;
using RAGNavigator.Application.Models;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.SmokeFixtures;
using Xunit;
using ContractRunResult = RAGNavigator.Contracts.RunResult;

namespace RAGNavigator.Tests;

public class AspireSmokeTests
{
    [Fact]
    public async Task AppHost_WebServesHealthAndChatWithFakes()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var cancellationToken = timeout.Token;

        var adminKey = Guid.NewGuid().ToString("N");
        var mcpToken = Guid.NewGuid().ToString("N");
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<AspireAppHost::Program>(
            ["--Ollama:UseContainer=false", "--Postgres:Persist=false", $"--Parameters:local-admin-key={adminKey}", $"--Parameters:local-mcp-token={mcpToken}"], (options, _) => options.DisableDashboard = true, cancellationToken);
        var fixtures = typeof(SmokeHostingStartup).Assembly;
        foreach (var resource in builder.Resources.OfType<ProjectResource>())
        {
            builder.CreateResourceBuilder(resource)
                .WithEnvironment("DOTNET_STARTUP_HOOKS", fixtures.Location)
                .WithEnvironment("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", fixtures.GetName().Name!);
        }

        await using var application = await builder.BuildAsync(cancellationToken);
        await application.StartAsync(cancellationToken);
        await application.ResourceNotifications.WaitForResourceHealthyAsync("web", cancellationToken);

        using var client = application.CreateHttpClient("web");
        using var health = await client.GetAsync("/health", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var response = await client.PostAsJsonAsync("/api/chat",
            new { question = "What is the SLA?" }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var chat = await response.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken);
        Assert.NotNull(chat);
        Assert.Equal(SmokeHostingStartup.Answer, chat.Answer);
        Assert.Equal("smoke-sla.md", Assert.Single(chat.Citations).FileName);

        client.DefaultRequestHeaders.Add("X-Admin-Key", adminKey);
        using var ingestion = await client.PostAsync("/api/admin/ingestions", null, cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, ingestion.StatusCode);
        var location = ingestion.Headers.Location;
        Assert.NotNull(location);

        IngestionJobStatus? job;
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            job = await client.GetFromJsonAsync<IngestionJobStatus>(location, cancellationToken);
        }
        while (job?.State is "queued" or "running");

        Assert.NotNull(job);
        Assert.Equal("completed", job.State);
        Assert.True(job.Summary?.ChunksIndexed > 0);
        var documents = await client.GetFromJsonAsync<SourceDocument[]>("/api/index/documents", cancellationToken);
        Assert.NotNull(documents);
        Assert.Contains(documents, document => document.FileName == "06-query-sequence.md");
        using var knowledge = application.CreateHttpClient("knowledge-service");
        using var denied = await knowledge.PostAsJsonAsync("/mcp", new { }, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal("Bearer", Assert.Single(denied.Headers.WwwAuthenticate).Scheme);

        knowledge.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", mcpToken);
        using var payload = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { data = new string('a', 16 * 1024) }),
            System.Text.Encoding.UTF8, "application/json");
        using var oversized = await knowledge.PostAsync("/mcp", payload, cancellationToken);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);

        await VerifyMcpAsync(knowledge, cancellationToken);

        var threadId = Guid.NewGuid();
        var evaluationPath = $"/internal/baseline/threads/{threadId}/runs";
        using var baseline = await knowledge.PostAsJsonAsync(evaluationPath, new { question = "What is the SLA?" }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, baseline.StatusCode);
        var run = await baseline.Content.ReadFromJsonAsync<ContractRunResult>(
            RAGNavigator.Contracts.ContractJson.Options, cancellationToken);
        Assert.NotNull(run);
        Assert.Equal(threadId, run.ThreadId);
        Assert.Equal("baseline", run.Route);
        Assert.Equal("The SLA is 99.9% [1].", run.Answer);
        var citation = Assert.Single(run.Citations);
        Assert.Equal(1, citation.Marker);
        Assert.NotNull(run.RetrievedChunks);
        Assert.Equal(Assert.Single(run.RetrievedChunks).ChunkId, citation.ChunkId);
        Assert.Equal(2, run.Usage.ModelCalls);
    }

    private static async Task VerifyMcpAsync(HttpClient client, CancellationToken token)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(client.BaseAddress!, "mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, client);
        await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: token);
        var tools = await mcp.ListToolsAsync(cancellationToken: token);
        Assert.Equal(["get_chunk", "list_documents", "search_knowledge_base"], tools.Select(tool => tool.Name).Order());
        Assert.All(tools, tool => Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint));
        Assert.Null(mcp.ServerCapabilities?.Resources);

        var search = await CallAsync("search_knowledge_base", new Dictionary<string, object?>
        {
            ["query"] = "runbook database failover procedure",
            ["top"] = 5,
        });
        var chunk = search.GetProperty("results")[0];
        var get = await CallAsync("get_chunk", new Dictionary<string, object?>
        {
            ["chunkId"] = chunk.GetProperty("chunkId").GetString(),
            ["expand"] = "neighbors",
        });
        Assert.Equal(chunk.GetProperty("sourceId").GetString(), get.GetProperty("chunk").GetProperty("sourceId").GetString());

        var firstPage = await CallAsync("list_documents", new Dictionary<string, object?> { ["limit"] = 1 });
        var nextPage = await CallAsync("list_documents", new Dictionary<string, object?>
        {
            ["limit"] = 1,
            ["cursor"] = firstPage.GetProperty("nextCursor").GetString(),
        });
        Assert.NotEqual(firstPage.GetProperty("documents")[0].GetProperty("sourceId").GetString(),
            nextPage.GetProperty("documents")[0].GetProperty("sourceId").GetString());

        var invalid = await mcp.CallToolAsync("search_knowledge_base", new Dictionary<string, object?>
        {
            ["query"] = "database",
            ["aclGroups"] = new[] { "engineering" },
        }, cancellationToken: token);
        Assert.True(invalid.IsError);
        var tooMany = await mcp.CallToolAsync("search_knowledge_base", new Dictionary<string, object?>
        {
            ["query"] = "database",
            ["top"] = 21,
        }, cancellationToken: token);
        Assert.True(tooMany.IsError);
        var controls = await mcp.CallToolAsync("search_knowledge_base", new Dictionary<string, object?>
        {
            ["query"] = "database\nfailover",
        }, cancellationToken: token);
        Assert.True(controls.IsError);
        Assert.Equal("invalid_arguments", controls.StructuredContent?.GetProperty("code").GetString());

        async Task<System.Text.Json.JsonElement> CallAsync(string name, Dictionary<string, object?> arguments)
        {
            var response = await mcp.CallToolAsync(name, arguments, cancellationToken: token);
            Assert.False(response.IsError ?? false);
            var contents = Assert.IsType<System.Text.Json.JsonElement>(response.StructuredContent);
            var schema = tools.Single(tool => tool.Name == name).ProtocolTool.OutputSchema;
            Assert.NotNull(schema);
            Assert.True(JsonSchema.FromText(schema.Value.GetRawText()).Evaluate(contents).IsValid);
            return contents;
        }
    }
}
