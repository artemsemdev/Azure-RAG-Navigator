extern alias AspireAppHost;

using System.Net;
using System.Net.Http.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using RAGNavigator.Application.Models;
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

        var builder = await DistributedApplicationTestingBuilder.CreateAsync<AspireAppHost::Program>(
            ["--Ollama:UseContainer=false", "--Postgres:Persist=false"], (options, _) => options.DisableDashboard = true, cancellationToken);
        var web = builder.Resources.OfType<ProjectResource>().Single(resource => resource.Name == "web");
        var fixtures = typeof(SmokeHostingStartup).Assembly;
        builder.CreateResourceBuilder(web)
            .WithEnvironment("DOTNET_STARTUP_HOOKS", fixtures.Location)
            .WithEnvironment("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", fixtures.GetName().Name!);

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
    }
}
