extern alias AspireAppHost;

using System.Net;
using System.Net.Http.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using RAGNavigator.Application.Models;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.SmokeFixtures;
using Xunit;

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
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<AspireAppHost::Program>(
            ["--Ollama:UseContainer=false", "--Postgres:Persist=false", $"--Parameters:local-admin-key={adminKey}"], (options, _) => options.DisableDashboard = true, cancellationToken);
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
    }
}
