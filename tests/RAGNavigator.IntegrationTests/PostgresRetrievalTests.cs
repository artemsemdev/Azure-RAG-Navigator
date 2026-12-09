using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.ML.Tokenizers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Npgsql;
using RAGNavigator.Application.Services;
using RAGNavigator.Infrastructure;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Search.Postgres;
using RAGNavigator.Knowledge.Services;
using RAGNavigator.Knowledge.Services.Chunking;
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

        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var profile = services.GetRequiredService<PostgresEmbeddingProfile>();
        var keyword = new PostgresRetrievalBackend(dataSource, profile, new("keyword", 5, false));
        var vector = new PostgresRetrievalBackend(dataSource, profile, new("vector", 5, false));
        var keywordResults = await keyword.RetrieveAsync(question with { Limit = 5 }, cancellationToken);
        var vectorResults = await vector.RetrieveAsync(question with { Limit = 5 }, cancellationToken);
        Assert.Equal("runbook", Assert.Single(keywordResults.Results).Chunk.DocumentId);
        Assert.Equal(2, vectorResults.CandidateCount);
        Assert.Equal(1.0 / 61, keywordResults.Results[0].Score, precision: 10);

        var compared = await backend.RetrieveAsync(question with
        {
            Limit = 5,
            Mode = "hybrid",
            PublicOnly = true,
            CallerGroups = ["operators"]
        }, cancellationToken);
        var scored = compared.Results[0];
        Assert.Equal("runbook", scored.Chunk.DocumentId);
        Assert.True(scored.FullTextScore > 0);
        Assert.Equal(1d, scored.VectorScore!.Value, precision: 10);
        Assert.DoesNotContain(compared.Results, result => result.Chunk.DocumentId == "restricted");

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

        var reader = services.GetRequiredService<IMcpKnowledgeReader>();
        Assert.Null(await reader.FetchChunkAsync(new("restricted", "neighbors"), cancellationToken));
        Assert.NotNull(await reader.FetchChunkAsync(new("restricted", "neighbors"), cancellationToken, ["operators"]));
        Assert.DoesNotContain((await reader.ListDocumentsAsync([], 10, "", cancellationToken)).Documents,
            document => document.SourceId == "restricted");
        Assert.Contains((await reader.ListDocumentsAsync([], 10, "", cancellationToken, callerGroups: ["operators"])).Documents,
            document => document.SourceId == "restricted");

        var source = await backend.RetrieveAsync(question with { SourceIds = ["unrelated"] }, cancellationToken);
        Assert.Equal("unrelated", Assert.Single(source.Results).Chunk.DocumentId);
        Assert.DoesNotContain(await index.GetIndexedDocumentsAsync(cancellationToken), item => item.DocumentId == "restricted");
    }

    [Fact]
    public async Task IncrementalIngestionKeepsUnchangedChunksAndRollsBackAlias()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        var embeddings = Substitute.For<IEmbeddingService>();
        embeddings.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<ReadOnlyMemory<float>>)call.Arg<IReadOnlyList<string>>()
                .Select(_ => new ReadOnlyMemory<float>(Vector(0))).ToArray());
        await using var services = CreateServices(container, embeddings);

        var index = services.GetRequiredService<ISearchIndexService>();
        var processor = services.GetRequiredService<DocumentProcessor>();
        var aliases = services.GetRequiredService<IIndexAliasManager>();
        var incremental = services.GetRequiredService<IIncrementalSearchIndex>();
        var folder = Directory.CreateTempSubdirectory("ragnavigator-37-");
        try
        {
            var manual = Path.Join(folder.FullName, "runbook-restore.md");
            var obsolete = Path.Join(folder.FullName, "standard-retired.md");
            const string text = "This technical document describes how the platform team restores persisted data and validates whether the application can safely serve requests after recovery.";
            await File.WriteAllTextAsync(manual, "---\nclassification: public\n---\n\n# Restore\n\n" + text, token);
            await File.WriteAllTextAsync(obsolete, "---\nclassification: public\n---\n\n# Retired\n\n" + text, token);
            await index.CreateOrUpdateIndexAsync(token);

            var first = await processor.IngestDocumentsAsync([folder.FullName], token);
            Assert.Equal(2, first.ChunksIndexed);
            var baseline = await index.GetIndexedDocumentsAsync(token);
            Assert.Equal(2, baseline.Count);

            var embedded = new List<long>();
            using var measurements = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Name == "ragnavigator.index.chunks_embedded")
                        listener.EnableMeasurementEvents(instrument);
                },
            };
            measurements.SetMeasurementEventCallback<long>((_, value, _, _) => embedded.Add(value));
            measurements.Start();
            embeddings.ClearReceivedCalls();
            var unchanged = await processor.IngestDocumentsAsync([folder.FullName], token);
            Assert.Equal(0, unchanged.ChunksIndexed);
            Assert.Contains(0L, embedded);
            await embeddings.DidNotReceiveWithAnyArgs().GenerateEmbeddingsAsync(default!, token);
            var stale = await incremental.ReadManifestAsync(token);

            Assert.Equal(2, await aliases.BuildAndSwapAsync(token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => incremental.ApplyAsync(stale.Revision, [], null, token));
            await File.WriteAllTextAsync(manual, "---\nclassification: public\n---\n\n# Revised Restore\n\n" + text, token);
            File.Delete(obsolete);
            Assert.Equal(1, (await processor.IngestDocumentsAsync([folder.FullName], token)).ChunksIndexed);
            var revised = Assert.Single(await index.GetIndexedDocumentsAsync(token));
            Assert.Equal("Revised Restore", revised.Title);

            Assert.Equal(1, await aliases.RollbackAsync(token));
            var restored = await index.GetIndexedDocumentsAsync(token);
            Assert.Equal(baseline.Select(document => document.FileName), restored.Select(document => document.FileName));
            Assert.Contains(restored, document => document.Title == "Restore");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ContextualIngestionSearchesEnrichmentAndReusesItWithoutMoreModelCalls()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        var embeddings = Substitute.For<IEmbeddingService>();
        embeddings.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), token)
            .Returns(call => (IReadOnlyList<ReadOnlyMemory<float>>)call.Arg<IReadOnlyList<string>>()
                .Select(_ => new ReadOnlyMemory<float>(Vector(0))).ToArray());
        var context = Substitute.For<IChunkContextGenerator>();
        context.PromptVersion.Returns("fixture-v1");
        context.GenerateAsync(Arg.Any<string>(), Arg.Any<DocumentChunk>(), token)
            .Returns(new GeneratedChunkContext("reconciliation", ModelCalls: 1));
        await using var services = CreateServices(container, embeddings, contextGenerator: context);
        var processor = services.GetRequiredService<DocumentProcessor>();
        var index = services.GetRequiredService<ISearchIndexService>();
        var folder = Directory.CreateTempSubdirectory("ragnavigator-111-");
        try
        {
            await File.WriteAllTextAsync(Path.Join(folder.FullName, "runbook-check.md"),
                "---\nclassification: public\n---\n\n# Check\n\nRestore the service, compare the state of its persisted data and record the result before resuming traffic.", token);
            await index.CreateOrUpdateIndexAsync(token);
            Assert.Equal(1, (await processor.IngestDocumentsAsync([folder.FullName], token)).ChunksIndexed);
            await embeddings.Received(1).GenerateEmbeddingsAsync(
                Arg.Is<IReadOnlyList<string>>(texts => texts.Single().StartsWith("reconciliation", StringComparison.Ordinal)), token);
            await context.Received(1).GenerateAsync(Arg.Any<string>(), Arg.Any<DocumentChunk>(), token);

            var backend = services.GetRequiredService<IRetrievalBackend>();
            var enriched = Assert.Single((await backend.RetrieveAsync(new RetrievalQuery("reconciliation", Vector(0)), token)).Results);
            var baseline = Assert.Single((await backend.RetrieveAsync(new RetrievalQuery("unmatched", Vector(0)), token)).Results);
            Assert.True(enriched.Score > baseline.Score);
            Assert.DoesNotContain("reconciliation", enriched.Chunk.Content);
            Assert.Equal(0, (await processor.IngestDocumentsAsync([folder.FullName], token)).ChunksIndexed);

            await index.DeleteAllDocumentsAsync(token);
            Assert.Equal(1, (await processor.IngestDocumentsAsync([folder.FullName], token)).ChunksIndexed);
            await context.Received(1).GenerateAsync(Arg.Any<string>(), Arg.Any<DocumentChunk>(), token);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "LocalModel")]
    public async Task QwenFastModelReturnsContextWithinOutputBudget()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        await using var services = CreateServices(container, contextual: true);
        var context = services.GetRequiredService<IChunkContextGenerator>();
        var chunk = Chunk("runbook", "Verify the database checksum before allowing traffic.", Vector(0), "runbook");

        var generated = await context.GenerateAsync(
            "# Indexing\n## Repair\nVerify the database checksum before allowing traffic. This is part of the production recovery procedure.",
            chunk, token);

        Assert.NotEmpty(generated.Text);
        Assert.Equal(1, generated.ModelCalls);
        Assert.InRange(generated.OutputTokens, 1, 100);
    }

    [Fact]
    public async Task SupersededAdrQuestionPrefersVisibleSuccessor()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        await using var services = CreateServices(container);
        var index = services.GetRequiredService<ISearchIndexService>();
        var backend = services.GetRequiredService<IRetrievalBackend>();

        await index.CreateOrUpdateIndexAsync(token);
        await index.UploadChunksAsync([
            Chunk("old-adr", "How we handle database failover", Vector(0), "adr",
                status: "superseded", reference: "ADR-001", successor: "ADR-002"),
            Chunk("private-adr", "Database failover", Vector(0), "adr", status: "superseded",
                groups: ["operators"], reference: "ADR-003", successor: "ADR-002"),
            Chunk("new-adr", "How we handle database failover", Vector(0), "adr",
                status: "accepted", reference: "ADR-002"),
        ], token);

        var question = new RetrievalQuery("What is the current ADR for database failover?", Vector(0));
        var active = await backend.RetrieveAsync(question, token);
        var successor = Assert.Single(active.Results);
        Assert.Equal("new-adr", successor.Chunk.DocumentId);
        Assert.Equal(["ADR-001"], successor.Supersedes);
        Assert.Contains("Supersedes: ADR-001", PromptBuilder.BuildUserPrompt(question.Text, active.Results), StringComparison.Ordinal);

        var history = await backend.RetrieveAsync(question with { IncludeSuperseded = true }, token);
        Assert.Equal(["new-adr", "old-adr"], history.Results.Select(result => result.Chunk.DocumentId));
        Assert.Equal("ADR-002", history.Results[1].Chunk.SupersededBy);
    }

    [Fact]
    public async Task IndexVersionsKeepBothChunkingStrategiesAndServeV2Parent()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        await using var services = CreateServices(container);
        var index = services.GetRequiredService<ISearchIndexService>();
        var aliases = services.GetRequiredService<IIndexAliasManager>();
        var backend = services.GetRequiredService<IRetrievalBackend>();
        var reader = services.GetRequiredService<IMcpKnowledgeReader>();
        var corpus = "---\nclassification: public\n---\n\n# Platform Guide" + Environment.NewLine + "## Backup" + Environment.NewLine +
            string.Join(' ', Enumerable.Repeat("Database backup and recovery steps.", 20));

        var v1 = new MarkdownDocumentChunker().Chunk(corpus, "guide-backup.md", "Platform Guide");
        await index.CreateOrUpdateIndexAsync(token);
        foreach (var chunk in v1)
            chunk.Embedding = Vector(0);
        await index.UploadChunksAsync(v1, token);

        var ranks = string.Join('\n', Enumerable.Range(0, 256).Select(value =>
            FormattableString.Invariant($"{Convert.ToBase64String([(byte)value])} {value}"))) + Environment.NewLine;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(ranks));
        var chunker = new StructureTokenChunker(TiktokenTokenizer.Create(stream, null, null), target: 120, overlap: 12);
        var v2 = chunker.Chunk(corpus, "guide-backup.md", "Platform Guide");
        Assert.True(v2.Count > v1.Count);

        await aliases.BuildAndSwapAsync(token);
        await index.DeleteAllDocumentsAsync(token);
        foreach (var chunk in v2)
            chunk.Embedding = Vector(0);
        await index.UploadChunksAsync(v2, token);

        var result = await reader.FetchChunkAsync(new(v2[0].ChunkId, "parent"), token);
        Assert.NotNull(result);
        var parent = Assert.Single(result.Expanded);
        Assert.Equal(v2[0].ParentId, parent.ChunkId);
        Assert.Equal(v2[0].ParentText, parent.Content);

        await aliases.RollbackAsync(token);
        var restored = await backend.RetrieveAsync(new RetrievalQuery("database backup", Vector(0)), token);
        Assert.Equal(v1.Count, restored.Results.Count);
        Assert.All(restored.Results, hit => Assert.Equal("v1-heading-chars", hit.Chunk.ChunkingStrategy));
    }

    [Fact]
    public async Task EmptyIndexAdoptsTheConfiguredProfileUntilItHasContent()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        await using var compressed = CreateServices(container, dimensions: 512, compression: "binary");
        var index = compressed.GetRequiredService<ISearchIndexService>();
        var vector = Vector(0).AsMemory(0, 512).ToArray();

        await Task.WhenAll(index.CreateOrUpdateIndexAsync(token), index.CreateOrUpdateIndexAsync(token));
        await index.UploadChunksAsync([Chunk("runbook", "Database failover", vector, "runbook")], token);
        var results = await compressed.GetRequiredService<IRetrievalBackend>()
            .RetrieveAsync(new RetrievalQuery("database failover", vector), token);
        Assert.Equal("runbook", Assert.Single(results.Results).Chunk.DocumentId);

        await using var standard = CreateServices(container);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            standard.GetRequiredService<ISearchIndexService>().CreateOrUpdateIndexAsync(token));
    }

    [Fact]
    public async Task ProfileRebuildPublishesCompressedIndexAndRejectsMismatchedHosts()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        await using var original = CreateServices(container);
        await original.GetRequiredService<ISearchIndexService>().CreateOrUpdateIndexAsync(token);
        // Content pins the profile: a host with other settings must rebuild before serving.
        await original.GetRequiredService<ISearchIndexService>().UploadChunksAsync(
            [Chunk("runbook", "Database failover", Vector(0), "runbook")], token);
        await using var wrongModel = CreateServices(container, model: "another-embedding:latest");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            wrongModel.GetRequiredService<ISearchIndexService>().CreateOrUpdateIndexAsync(token));
        var embeddings = Substitute.For<IEmbeddingService>();
        var vector = Vector(0).AsMemory(0, 512).ToArray();
        embeddings.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), token)
            .Returns(call => (IReadOnlyList<ReadOnlyMemory<float>>)call.Arg<IReadOnlyList<string>>()
                .Select(_ => new ReadOnlyMemory<float>(vector)).ToArray());
        await using var target = CreateServices(container, embeddings, dimensions: 512, compression: "binary");
        var targetIndex = target.GetRequiredService<ISearchIndexService>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => targetIndex.CreateOrUpdateIndexAsync(token));

        var folder = Directory.CreateTempSubdirectory("ragnavigator-112-");
        try
        {
            await File.WriteAllTextAsync(Path.Join(folder.FullName, "runbook-restore.md"),
                "---\nclassification: public\n---\n\n# Restore\n\nRestore the service, compare the state of its persisted data and record the result before resuming traffic.", token);
            Assert.Equal(2, await target.GetRequiredService<PostgresProfileRebuild>().RunAsync([folder.FullName], token));
            await targetIndex.CreateOrUpdateIndexAsync(token);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                original.GetRequiredService<ISearchIndexService>().CreateOrUpdateIndexAsync(token));
            var query = new RetrievalQuery("restore", vector);
            var results = await target.GetRequiredService<IRetrievalBackend>().RetrieveAsync(query, token);
            Assert.Equal("runbook-restore.md", Assert.Single(results.Results).Chunk.FileName);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                target.GetRequiredService<IRetrievalBackend>().RetrieveAsync(query with { Embedding = Vector(0) }, token));

            Assert.Equal(1, await target.GetRequiredService<IIndexAliasManager>().RollbackAsync(token));
            await original.GetRequiredService<ISearchIndexService>().CreateOrUpdateIndexAsync(token);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "LocalModel")]
    public async Task CompareVectorProfilesOnGoldenQueries()
    {
        var token = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(token);
        await using var baseline = CreateServices(container);
        var model = baseline.GetRequiredService<IEmbeddingService>();
        var cache = new Dictionary<string, ReadOnlyMemory<float>>(StringComparer.Ordinal);
        var corpus = FindRepoRoot();
        string[] folders = [Path.Join(corpus, "sample-data"), Path.Join(corpus, "docs", "architecture")];

        foreach (var (dimensions, compression) in new[] { (1024, "halfvec"), (768, "halfvec"), (512, "halfvec"), (768, "binary") })
        {
            var embeddings = new BenchmarkEmbeddings(model, cache, dimensions);
            await using var services = CreateServices(container, embeddings, dimensions: dimensions, compression: compression);
            await services.GetRequiredService<PostgresProfileRebuild>().RunAsync(folders, token);
            var backend = services.GetRequiredService<IRetrievalBackend>();
            var observations = new List<double>();
            var recall = new List<double>();
            foreach (var question in GoldenQuestionCatalog.All)
            {
                var query = new RetrievalQuery(question.Question, await embeddings.GenerateEmbeddingAsync(question.Question, token), 5);
                var result = await backend.RetrieveAsync(query, token);
                recall.Add(RetrievalEvaluator.EvaluateSourceRecall(question, result.Results).SourceRecall);
                for (var iteration = 0; iteration < 10; iteration++)
                {
                    var started = Stopwatch.GetTimestamp();
                    await backend.RetrieveAsync(query, token);
                    observations.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }
            }

            var database = services.GetRequiredService<NpgsqlDataSource>();
            await using var command = database.CreateCommand("""
                SELECT count(*)::integer, (
                    SELECT sum(pg_relation_size(i.indexrelid))::bigint
                    FROM knowledge_index k JOIN pg_index i ON i.indrelid = to_regclass(format('chunk_v%s', k.active_version))
                    JOIN pg_class c ON c.oid = i.indexrelid JOIN pg_am a ON a.oid = c.relam
                    WHERE a.amname = 'hnsw')
                FROM chunk
                """);
            await using var reader = await command.ExecuteReaderAsync(token);
            Assert.True(await reader.ReadAsync(token));
            observations.Sort();
            var p95 = observations[(int)Math.Ceiling(observations.Count * 0.95) - 1];
            output.WriteLine($"{dimensions} {compression}: {reader.GetInt32(0)} chunks, recall@5 {recall.Average():P0}, p95 {p95:F2} ms, HNSW {reader.GetInt64(1)} bytes");
        }
    }

    private sealed class BenchmarkEmbeddings(
        IEmbeddingService model, Dictionary<string, ReadOnlyMemory<float>> cache, int dimensions) : IEmbeddingService
    {
        public async Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(string text, CancellationToken cancellationToken = default) =>
            (await GenerateEmbeddingsAsync([text], cancellationToken))[0];

        public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(
            IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            var missing = texts.Where(text => !cache.ContainsKey(text)).Distinct(StringComparer.Ordinal).ToArray();
            if (missing.Length != 0)
            {
                var generated = await model.GenerateEmbeddingsAsync(missing, cancellationToken);
                for (var i = 0; i < missing.Length; i++)
                    cache.Add(missing[i], generated[i]);
            }
            return texts.Select(text => cache[text][..dimensions]).ToArray();
        }
    }

    [Fact]
    [Trait("Category", "LocalModel")]
    public async Task DocsCorpusMeetsGoldenQuestionsAndLatencyBudget()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = BuildContainer();
        await container.StartAsync(cancellationToken);
        var rerankerEndpoint = Environment.GetEnvironmentVariable("RAGNAV_TEST_RERANKER_ENDPOINT");
        await using var services = CreateServices(container, rerankerEndpoint: rerankerEndpoint);
        await services.GetRequiredService<ISearchIndexService>().CreateOrUpdateIndexAsync(cancellationToken);
        var corpus = FindRepoRoot();
        var summary = await services.GetRequiredService<DocumentProcessor>().IngestDocumentsAsync(
            [Path.Join(corpus, "sample-data"), Path.Join(corpus, "docs", "architecture")], cancellationToken);
        Assert.True(summary.ChunksIndexed > 0);
        Assert.Equal(0, summary.FilesFailed);

        var embeddings = services.GetRequiredService<IEmbeddingService>();
        var backend = services.GetRequiredService<IRetrievalBackend>();
        var hybrid = services.GetRequiredService<PostgresRetrievalBackend>();
        var observations = new List<double>();
        var rerankedObservations = new List<double>();
        var failures = new List<string>();
        foreach (var question in GoldenQuestionCatalog.All)
        {
            var vector = await embeddings.GenerateEmbeddingAsync(question.Question, cancellationToken);
            var query = new RetrievalQuery(question.Question, vector, Limit: 5);
            var first = await hybrid.RetrieveAsync(query, cancellationToken);
            var evaluation = RetrievalEvaluator.EvaluateSourceRecall(question, first.Results);
            var files = string.Join(", ", first.Results.Select(result => result.Chunk.FileName));
            output.WriteLine($"{question.Id}: {evaluation.SourceRecall:F2}, top five: {files}");
            if (!evaluation.Passed)
                failures.Add($"{question.Id}: {files}");

            for (var iteration = 0; iteration < 10; iteration++)
            {
                var started = Stopwatch.GetTimestamp();
                await hybrid.RetrieveAsync(query, cancellationToken);
                observations.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }

            if (rerankerEndpoint is not null)
            {
                var started = Stopwatch.GetTimestamp();
                var reranked = await backend.RetrieveAsync(query, cancellationToken);
                rerankedObservations.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                Assert.Equal(50, reranked.CandidateCount);
                var after = RetrievalEvaluator.EvaluateSourceRecall(question, reranked.Results);
                output.WriteLine($"{question.Id} after reranking: {after.SourceRecall:F2}, top five: " +
                    string.Join(", ", reranked.Results.Select(result => $"{result.Chunk.FileName} ({result.RerankerScore:F2})")));
            }
        }

        if (rerankedObservations.Count > 0)
            output.WriteLine($"Reranked retrieval slowest: {rerankedObservations.Max():F2} ms");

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

    private static ServiceProvider CreateServices(PostgreSqlContainer container, IEmbeddingService? embeddings = null,
        string? rerankerEndpoint = null, IChunkContextGenerator? contextGenerator = null, bool contextual = false,
        int dimensions = 1024, string compression = "halfvec", string? model = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:knowledge"] = container.GetConnectionString(),
            ["Features:Reranker"] = (rerankerEndpoint is not null).ToString(),
            ["Reranker:Endpoint"] = rerankerEndpoint,
            ["Ollama:EmbeddingDimensions"] = dimensions.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres:VectorCompression"] = compression,
            ["MODEL_EMBEDDINGS"] = model,
            ["Features:ContextualRetrieval"] = contextual.ToString(),
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        if (embeddings is not null)
            services.AddSingleton(embeddings);
        services.AddLocalModelServices(config);
        if (contextGenerator is not null)
        {
            services.AddSingleton(contextGenerator);
            services.AddSingleton<IChunkContextCache, PostgresChunkContextCache>();
        }
        return services.BuildServiceProvider();
    }

    private static DocumentChunk Chunk(
        string id, string heading, float[] vector, string type, string status = "current", string[]? groups = null, string? reference = null, string? successor = null) =>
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
            DocumentReference = reference,
            SupersededBy = successor,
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
