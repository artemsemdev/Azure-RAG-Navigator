using NSubstitute;
using RAGNavigator.Application.Configuration;
using RAGNavigator.Application.Services;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class RankedRetrievalBackendTests
{
    [Fact]
    public async Task ReranksFiftyFusedHitsBeforeCutoffAndIgnoresFusedScoreAsThreshold()
    {
        var backend = Substitute.For<IRetrievalBackend>();
        var reranker = Substitute.For<IReranker>();
        var candidates = Enumerable.Range(0, 50).Select(Hit).ToArray();
        var scores = new double[50];
        scores[^1] = 0.8;
        scores[0] = 0.2;
        scores[1] = 0.1;
        var token = TestContext.Current.CancellationToken;
        backend.RetrieveAsync(Arg.Is<RetrievalQuery>(query => query.Limit == 50), token)
            .Returns(new RetrievalPage(candidates, 75));
        reranker.ScoreAsync("test", candidates, token).Returns(scores);
        var ranked = new RankedRetrievalBackend(backend, new RagOptions { MinimumRerankerScore = 0.15 }, reranker);

        var results = await ranked.RetrieveAsync(new RetrievalQuery("test", new float[1024], Limit: 5), token);

        Assert.Equal(50, results.CandidateCount);
        Assert.Equal(["chunk-49", "chunk-0"], results.Results.Select(result => result.Chunk.ChunkId));
        Assert.Equal(0.8, results.Results[0].RerankerScore);
        Assert.Equal(candidates[^1].Score, results.Results[0].Score);
    }

    [Fact]
    public async Task DisabledRerankerKeepsFusedOrderWithNoThreshold()
    {
        var backend = Substitute.For<IRetrievalBackend>();
        var query = new RetrievalQuery("test", new float[1024], Limit: 1);
        var token = TestContext.Current.CancellationToken;
        backend.RetrieveAsync(query, token).Returns(new RetrievalPage([Hit(49)], 75));
        var ranked = new RankedRetrievalBackend(backend, new RagOptions { MinimumRerankerScore = 1 });

        var result = Assert.Single((await ranked.RetrieveAsync(query, token)).Results);

        Assert.Equal("chunk-49", result.Chunk.ChunkId);
        Assert.Null(result.RerankerScore);
    }

    private static RetrievalResult Hit(int index) => new()
    {
        Chunk = new DocumentChunk
        {
            ChunkId = $"chunk-{index}",
            DocumentId = "test",
            FileName = "test.md",
            DocumentTitle = "Test",
            Section = "Test",
            ChunkIndex = index,
            Content = "Chunk",
        },
        Score = 1.0 / (61 + index),
    };
}
