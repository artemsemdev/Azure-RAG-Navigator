using System.Net.Http.Json;
using System.Text.Json.Serialization;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Infrastructure.AI;

public sealed class TeiReranker(HttpClient client) : IReranker
{
    public async Task<IReadOnlyList<double>> ScoreAsync(
        string query, IReadOnlyList<RetrievalResult> candidates, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        // TEI accepts 32 pairs per request by default. Cross-encoder scores are independent per pair.
        var scores = new double[candidates.Count];
        var offset = 0;
        foreach (var batch in candidates.Chunk(32))
        {
            using var response = await client.PostAsJsonAsync("/rerank", new
            {
                query,
                texts = batch.Select(candidate => candidate.Chunk.Content).ToArray(),
                raw_scores = false,
            }, cancellationToken);
            response.EnsureSuccessStatusCode();

            var ranked = await response.Content.ReadFromJsonAsync<Rank[]>(cancellationToken)
                ?? throw new InvalidOperationException("The reranker returned no candidate scores.");
            if (ranked.Length != batch.Length)
                throw new InvalidOperationException("The reranker did not score every retrieval candidate.");

            var seen = new HashSet<int>();
            foreach (var rank in ranked)
            {
                if (rank.Index < 0 || rank.Index >= batch.Length || !seen.Add(rank.Index)
                    || !double.IsFinite(rank.Score) || rank.Score is < 0 or > 1)
                {
                    throw new InvalidOperationException("The reranker returned an invalid score or candidate index.");
                }

                scores[offset + rank.Index] = rank.Score;
            }

            offset += batch.Length;
        }

        return scores;
    }

    private sealed record Rank(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("score")] double Score);
}
