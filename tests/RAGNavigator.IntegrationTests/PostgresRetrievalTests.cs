using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RAGNavigator.Infrastructure;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Search.Postgres;
using RAGNavigator.Knowledge.Services;
using RAGNavigator.Tests.Evaluation;
using Testcontainers.PostgreSql;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class PostgresRetrievalTests(ITestOutputHelper output)
{
    [Fact]
    public async Task HybridSearchRanksAndTrimsBothCandidateLists()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(cancellationToken);
        await using var services = CreateServices(container);
        var index = services.GetRequiredService<ISearchIndexService>();
        var backend = services.GetRequiredService<IRetrievalBackend>();

        // Both replicas can migrate concurrently, and repeated calls are safe.
        await Task.WhenAll(index.CreateOrUpdateIndexAsync(cancellationToken), index.CreateOrUpdateIndexAsync(cancellationToken));
        await index.UploadChunksAsync([
            Chunk("runbook", "Database failover", Vector(0), "runbook"),
            Chunk("unrelated", "API design", Vector(1), "guide"),
            Chunk("restricted", "Database failover", Vector(0), "runbook", groups: ["operators"]),
            Chunk("historical", "Database failover", Vector(0), "runbook", status: "superseded"),
        ], cancellationToken);

        var question = new RetrievalQuery("How can I handle this unusual database failover incident?", Vector(0), Limit: 1);
        var publicResults = await backend.RetrieveAsync(question, cancellationToken);
        var top = Assert.Single(publicResults.Results);
        Assert.Equal("runbook", top.Chunk.DocumentId);
        Assert.Equal(2, publicResults.CandidateCount);
        Assert.Equal(new DateOnly(2026, 1, 25), top.Chunk.DocumentDate);
        Assert.Equal("Operations", top.Chunk.DocumentOwner);

        var byType = await backend.RetrieveAsync(question with { DocTypes = ["guide"] }, cancellationToken);
        Assert.Equal("guide", Assert.Single(byType.Results).Chunk.DocType);
        Assert.Equal(2.0 / 61, top.Score, precision: 10);

        var allowed = await backend.RetrieveAsync(question with
        {
            Limit = 5,
            DocTypes = ["runbook"],
            CallerGroups = ["operators"],
            IncludeSuperseded = true,
        }, cancellationToken);
        Assert.Equal(["historical", "restricted", "runbook"], allowed.Results.Select(result => result.Chunk.DocumentId).Order());

        var denied = await backend.RetrieveAsync(question with { SourceIds = ["restricted"] }, cancellationToken);
        Assert.Empty(denied.Results);
        Assert.Equal(0, denied.CandidateCount);

        var source = await backend.RetrieveAsync(question with { SourceIds = ["unrelated"] }, cancellationToken);
        Assert.Equal("unrelated", Assert.Single(source.Results).Chunk.DocumentId);
        Assert.DoesNotContain(await index.GetIndexedDocumentsAsync(cancellationToken), item => item.DocumentId == "restricted");
    }

    [Fact]
    [Trait("Category", "LocalModel")]
    public async Task DocsCorpusMeetsGoldenQuestionsAndLatencyBudget()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(cancellationToken);
        await using var services = CreateServices(container);
        await services.GetRequiredService<ISearchIndexService>().CreateOrUpdateIndexAsync(cancellationToken);
        var corpus = FindRepoRoot();
        var summary = await services.GetRequiredService<DocumentProcessor>().IngestDocumentsAsync(
            [Path.Join(corpus, "sample-data"), Path.Join(corpus, "docs", "architecture")], cancellationToken);
        Assert.True(summary.ChunksIndexed > 0);
        Assert.Equal(0, summary.FilesFailed);

        var embeddings = services.GetRequiredService<IEmbeddingService>();
        var backend = services.GetRequiredService<IRetrievalBackend>();
        var observations = new List<double>();
        var failures = new List<string>();
        foreach (var question in GoldenQuestionCatalog.All)
        {
            var vector = await embeddings.GenerateEmbeddingAsync(question.Question, cancellationToken);
            var query = new RetrievalQuery(question.Question, vector, Limit: 5);
            var first = await backend.RetrieveAsync(query, cancellationToken);
            var evaluation = RetrievalEvaluator.EvaluateSourceRecall(question, first.Results);
            var files = string.Join(", ", first.Results.Select(result => result.Chunk.FileName));
            output.WriteLine($"{question.Id}: {evaluation.SourceRecall:F2}, top five: {files}");
            if (!evaluation.Passed)
                failures.Add($"{question.Id}: {files}");

            for (var iteration = 0; iteration < 10; iteration++)
            {
                var started = Stopwatch.GetTimestamp();
                await backend.RetrieveAsync(query, cancellationToken);
                observations.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        observations.Sort();
        var p95 = observations[(int)Math.Ceiling(observations.Count * 0.95) - 1];
        output.WriteLine($"{summary.ChunksIndexed} chunks, {observations.Count} queries, p95 {p95:F2} ms");
        Assert.True(p95 < 300, $"p95 was {p95:F2} ms");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static PostgreSqlContainer BuildContainer() =>
        new PostgreSqlBuilder($"{PostgresRuntime.Image}:{PostgresRuntime.Tag}@sha256:{PostgresRuntime.Digest}")
            .WithPassword(Guid.NewGuid().ToString("N"))
            .WithCreateParameterModifier(parameters =>
            {
                var ports = parameters.HostConfig?.PortBindings
                    ?? throw new InvalidOperationException("The PostgreSQL test container has no port binding.");
                ports["5432/tcp"][0].HostIP = "127.0.0.1";
            })
            .Build();

    private static ServiceProvider CreateServices(PostgreSqlContainer container)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:knowledge"] = container.GetConnectionString(),
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalModelServices(config);
        return services.BuildServiceProvider();
    }

    private static DocumentChunk Chunk(
        string id, string heading, float[] vector, string type, string status = "current", string[]? groups = null) =>
        new()
        {
            ChunkId = id,
            DocumentId = id,
            DocumentTitle = heading,
            FileName = id + ".md",
            Section = heading,
            ChunkIndex = 0,
            Content = heading,
            Embedding = vector,
            DocType = type,
            Status = status,
            AclGroups = groups ?? [],
            DocumentDate = new DateOnly(2026, 1, 25),
            DocumentOwner = "Operations",
        };

    private static float[] Vector(int position)
    {
        var vector = new float[1024];
        vector[position] = 1;
        return vector;
    }

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Join(directory.FullName, "RAGNavigator.slnx")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Cannot locate the RAG Navigator repository.");
    }
}
