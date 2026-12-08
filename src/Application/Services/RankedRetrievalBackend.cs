using RAGNavigator.Application.Configuration;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Application.Services;

public sealed class RankedRetrievalBackend(
    IRetrievalBackend backend, RagOptions options, IReranker? reranker = null, bool providerReranks = false)
    : IRetrievalBackend, IRetrievalService
{
    public async Task<RetrievalPage> RetrieveAsync(RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (reranker is null && !providerReranks)
            return await backend.RetrieveAsync(query, cancellationToken);

        var candidates = await backend.RetrieveAsync(
            query with { Limit = Math.Max(query.Limit, options.CandidatePoolSize) }, cancellationToken);
        if (candidates.Results.Count == 0)
            return candidates;

        var ranked = candidates.Results;
        if (reranker is not null)
        {
            var scores = await reranker.ScoreAsync(query.Text, candidates.Results, cancellationToken);
            if (scores.Count != candidates.Results.Count)
                throw new InvalidOperationException("The reranker did not score every retrieval candidate.");
            ranked = candidates.Results.Select((hit, index) => new RetrievalResult
            {
                Chunk = hit.Chunk,
                Score = hit.Score,
                RerankerScore = scores[index],
                Caption = hit.Caption,
                Supersedes = hit.Supersedes,
            }).ToArray();
        }

        return new RetrievalPage(ranked
            .Where(hit => hit.RerankerScore >= options.MinimumRerankerScore)
            .OrderByDescending(hit => hit.RerankerScore)
            .ThenByDescending(hit => hit.Score)
            .Take(query.Limit).ToArray(), candidates.Results.Count);
    }

    public async Task<IReadOnlyList<RetrievalResult>> SearchAsync(
        string query, ReadOnlyMemory<float> queryEmbedding, int topK = 5, CancellationToken cancellationToken = default) =>
        (await RetrieveAsync(new RetrievalQuery(query, queryEmbedding, topK), cancellationToken)).Results;
}
