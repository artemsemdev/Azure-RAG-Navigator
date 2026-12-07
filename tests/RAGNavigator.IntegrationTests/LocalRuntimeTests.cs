using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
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
        using var reindex = await client.PostAsync("/api/admin/ingestions", null);

        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, chat.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, documents.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reindex.StatusCode);
    }

    [Fact]
    public async Task DefaultProfile_ExposesOpenApi31WithAllApiPaths()
    {
        await using var application = new WebApplicationFactory<Program>();
        using var client = application.CreateClient();
        using var document = await client.GetFromJsonAsync<JsonDocument>("/openapi/v1.json");

        Assert.NotNull(document);
        Assert.StartsWith("3.1.", document.RootElement.GetProperty("openapi").GetString());
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/chat").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/admin/ingestions").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/index/documents").TryGetProperty("get", out _));
    }

    [Fact]
    public async Task Scalar_UsesCspNonceAndIsAvailableOnlyInDevelopment()
    {
        await using var application = new WebApplicationFactory<Program>();
        using var development = application.CreateClient();
        await using var production = application.WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var productionClient = production.CreateClient();
        using var reference = await development.GetAsync("/scalar/v1");
        using var hidden = await productionClient.GetAsync("/scalar/v1");

        Assert.Equal(HttpStatusCode.OK, reference.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        var page = await reference.Content.ReadAsStringAsync();
        var nonce = Regex.Match(page, "nonce=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(nonce);
        Assert.Contains($"script-src 'self' 'nonce-{nonce}'", reference.Headers.GetValues("Content-Security-Policy").Single());
    }
}
