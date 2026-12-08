using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Services;
using Xunit;
using RAGNavigator.Knowledge.Service;

namespace RAGNavigator.Tests;

public sealed class KnowledgeIngestionTests
{
    [Theory]
    [InlineData("azure", true)]
    [InlineData("local", false)]
    public async Task EvaluationRouteIsUnavailableOutsideEnabledLocalProfile(string profile, bool enabled)
    {
        var key = Guid.NewGuid().ToString("N");
        await using var root = new WebApplicationFactory<KnowledgeServiceMarker>();
        await using var factory = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Runtime:Profile", profile);
            builder.UseSetting("Knowledge:EnableBaselineEvaluation", enabled.ToString());
            builder.UseSetting("Security:McpBearerToken", key);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(Substitute.For<ISearchIndexService>());
                services.AddSingleton(Substitute.For<IDocumentChunkReader>());
                services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
                services.AddSingleton<DocumentProcessor>();
            });
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        using var response = await client.PostAsJsonAsync($"/internal/baseline/threads/{Guid.NewGuid()}/runs",
            new { question = "What is the SLA?" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AdminQueueIngestsRealCorpusWithFakeIndex()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var embeddings = Substitute.For<IEmbeddingService>();
        embeddings.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(info => EmbedAsync(info.Arg<IReadOnlyList<string>>(), info.Arg<CancellationToken>()));

        async Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken token)
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
            return texts.Select(_ => new ReadOnlyMemory<float>([1f])).ToArray();
        }

        var index = Substitute.For<ISearchIndexService>();
        var reader = Substitute.For<IDocumentChunkReader>();
        reader.ReadAsync("example", Arg.Any<CancellationToken>())
            .Returns([new IndexedChunk("example_0", 0, "Architecture", "Example chunk.")]);

        var adminKey = Guid.NewGuid().ToString("N");
        await using var root = new WebApplicationFactory<KnowledgeServiceMarker>();
        await using var factory = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Security:AdminApiKey", adminKey);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(embeddings);
                services.AddSingleton(index);
                services.AddSingleton(reader);
                services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
                services.AddSingleton<DocumentProcessor>();
            });
        });

        using var client = factory.CreateClient();
        using var rejected = await client.PostAsync("/admin/ingestions", null, token);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        client.DefaultRequestHeaders.Add("X-Admin-Key", adminKey);
        try
        {
            using var accepted = await client.PostAsync("/admin/ingestions", null, token);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var location = accepted.Headers.Location;
            Assert.NotNull(location);

            await started.Task.WaitAsync(token);
            var running = await client.GetFromJsonAsync<IngestionJobStatus>(location, token);
            Assert.NotNull(running);
            Assert.Equal("running", running.State);
            Assert.True(running.Progress?.FilesProcessed > 2);

            release.TrySetResult();
            IngestionJobStatus? job;
            do
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25), token);
                job = await client.GetFromJsonAsync<IngestionJobStatus>(location, token);
            }
            while (job?.State is "queued" or "running");

            Assert.NotNull(job);
            Assert.Equal("completed", job.State);
            var summary = Assert.IsType<IngestionSummary>(job.Summary);
            Assert.True(summary.ChunksIndexed > 10);
            Assert.Equal(0, summary.FilesFailed);
            await index.Received(1).UploadChunksAsync(
                Arg.Is<IReadOnlyList<DocumentChunk>>(chunks =>
                    chunks.Any(chunk => chunk.FileName == "06-query-sequence.md") &&
                    chunks.Any(chunk => chunk.FileName == "runbook-database-failover.md")),
                Arg.Any<CancellationToken>());

            var chunks = await client.GetFromJsonAsync<IndexedChunk[]>("/documents/example/chunks", token);
            Assert.NotNull(chunks);
            Assert.Equal("example_0", Assert.Single(chunks).ChunkId);
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
