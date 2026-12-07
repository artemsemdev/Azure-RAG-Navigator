using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace RAGNavigator.Tests;

public class LocalRuntimeTests
{
    [Fact]
    public async Task DefaultProfile_ServesPagesWithoutAzureConfiguration()
    {
        await using var application = new WebApplicationFactory<Program>();
        using var client = application.CreateClient();
        using var home = await client.GetAsync("/");
        using var health = await client.GetAsync("/health");
        using var alive = await client.GetAsync("/alive");
        using var chat = await client.PostAsJsonAsync("/api/chat", new { question = "Hello" });
        using var documents = await client.GetAsync("/api/index/documents");
        using var reindex = await client.PostAsync("/api/index/reindex", null);

        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, chat.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, documents.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reindex.StatusCode);
    }
}
