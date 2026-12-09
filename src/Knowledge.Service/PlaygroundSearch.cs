using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using RAGNavigator.Application.Services;
using RAGNavigator.Contracts;
using RAGNavigator.Infrastructure.AI;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Search.Offline;
using RAGNavigator.Knowledge.Search.Postgres;
using RAGNavigator.Knowledge.Services;
using RAGNavigator.Knowledge.Services.Chunking;

namespace RAGNavigator.Knowledge.Service;

internal sealed partial class PlaygroundSearch(IServiceProvider services, IConfiguration config, IEmbeddingService embeddings)
{
    private static readonly string[] Modes = ["keyword", "vector", "hybrid", "reranker"];
    private static readonly string[] Strategies = ["v1-heading-chars", StructureTokenChunker.Strategy];
    private readonly ConcurrentDictionary<(string, bool), Lazy<Task<OfflineKnowledgeIndex>>> _indexes = new();
    private readonly Lazy<Dictionary<string, Relevance[]>> _labels = new(LoadLabels);
    private bool Offline => string.Equals(config["RAGNAV_MODE"], "offline", StringComparison.OrdinalIgnoreCase);
    private IReranker? Reranker => services.GetService<IReranker>();
    private string? TokenizerPath => config["Chunking:TokenizerPath"];
    public PlaygroundCapabilities Capabilities => new(Offline, Reranker is not null, Offline, Offline && File.Exists(TokenizerPath));

    public static void MapPlaygroundSearch(WebApplication app, bool offline)
    {
        var group = app.MapGroup("/library/playground");
        if (offline)
            group.AddEndpointFilter((context, next) => Program.IsLoopback(context.HttpContext)
                ? next(context) : ValueTask.FromResult<object?>(TypedResults.StatusCode(403)));
        else
            group.RequireAuthorization("mcp");
        group.MapGet("", (PlaygroundSearch search) => TypedResults.Ok(search.Capabilities));
        group.MapPost("", async Task<IResult> (PlaygroundRequest request, PlaygroundSearch search, CancellationToken token) =>
        {
            if (!search.Validate(request, out var query))
                return TypedResults.Problem(statusCode: 400, detail: "Choose supported retrieval settings and enter a question.");
            return TypedResults.Ok(await Task.WhenAll(request.Variants.Select(variant => search.RunAsync(query, variant, token))));
        });
    }

    private bool Validate(PlaygroundRequest request, out string query)
    {
        query = "";
        if (request.Question is not { Length: > 0 and <= 2000 } question || request.Variants?.Count != 2)
            return false;

        query = InputSanitizer.Sanitize(question).SanitizedInput;
        var capabilities = Capabilities;
        return query.Length > 0 && request.Variants.All(variant => Supports(variant, capabilities));
    }

    private static bool Supports(PlaygroundVariant? variant, PlaygroundCapabilities capabilities)
    {
        if (variant is null || variant.Top is < 1 or > 20 || variant.Threshold is < 0 or > 1)
            return false;
        if (!Modes.Contains(variant.Mode, StringComparer.Ordinal) || (variant.Mode == "reranker" && !capabilities.Reranker))
            return false;
        if (!capabilities.VariantIndexes)
            return variant.Chunking is null && variant.Contextual is null;

        return variant.Chunking switch
        {
            null => true,
            StructureTokenChunker.Strategy => capabilities.V2Chunking,
            _ => Strategies.Contains(variant.Chunking, StringComparer.Ordinal)
        };
    }

    private async Task<PlaygroundColumn> RunAsync(string query, PlaygroundVariant variant, CancellationToken token)
    {
        var backend = await BackendAsync(variant, token);
        var parts = variant.MultiQuery ? CompoundQuery().Split(query).Where(part => part.Length > 2).Take(3).ToArray() : [];
        var queries = new[] { query }.Concat(parts.Where(part => part != query));
        var keywordScores = new Dictionary<string, double>(StringComparer.Ordinal);
        var vectorScores = new Dictionary<string, double>(StringComparer.Ordinal);
        var candidates = new Dictionary<string, RetrievalResult>(StringComparer.Ordinal);
        foreach (var part in queries)
        {
            var embedding = await embeddings.GenerateEmbeddingAsync(part, token);
            var request = new RetrievalQuery(part, embedding, Math.Max(variant.Top, 30)) { PublicOnly = true };
            var words = await backend.RetrieveAsync(request with { Mode = "keyword" }, token);
            var vectors = await backend.RetrieveAsync(request with { Mode = "vector" }, token);
            foreach (var hit in words.Results)
                keywordScores.TryAdd(hit.Chunk.ChunkId, hit.FullTextScore ?? hit.Score);
            foreach (var hit in vectors.Results)
                vectorScores.TryAdd(hit.Chunk.ChunkId, hit.VectorScore ?? hit.Score);
            var page = variant.Mode switch
            {
                "keyword" => words,
                "vector" => vectors,
                _ => await backend.RetrieveAsync(request with { Mode = "hybrid" }, token)
            };
            var improvements = page.Results.Where(hit =>
                !candidates.TryGetValue(hit.Chunk.ChunkId, out var previous) || hit.Score > previous.Score);
            foreach (var hit in improvements)
                candidates[hit.Chunk.ChunkId] = hit;
        }

        var ranked = candidates.Values.OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Chunk.ChunkId, StringComparer.Ordinal).Take(60).ToArray();
        if (variant.Mode == "reranker" && Reranker is { } reranker && ranked.Length > 0)
        {
            var reranked = await reranker.ScoreAsync(query, ranked, token);
            ranked = ranked.Select((hit, rank) => new RetrievalResult { Chunk = hit.Chunk, Score = hit.Score, RerankerScore = reranked[rank] })
                .Where(hit => hit.RerankerScore >= variant.Threshold).OrderByDescending(hit => hit.RerankerScore).ToArray();
        }
        var labels = _labels.Value.GetValueOrDefault(query);
        var unique = new HashSet<(string, string)>();
        var results = ranked.Take(variant.Top).Select(hit =>
        {
            var chunk = hit.ToChunkHit(hit.Chunk.DocType, RetrievalContractMapping.GetSectionPath(hit.Chunk));
            var relevant = labels?.FirstOrDefault(label => label.File == chunk.FileName && chunk.SectionPath.Contains(label.Section, StringComparer.Ordinal));
            var grade = relevant is not null && unique.Add((relevant.File, relevant.Section)) ? relevant.Grade : 0;
            return new PlaygroundHit(chunk,
                keywordScores.TryGetValue(chunk.ChunkId, out var word) ? word : null,
                vectorScores.TryGetValue(chunk.ChunkId, out var vector) ? vector : null,
                grade);
        }).ToArray();
        double? recall = labels is { Length: > 0 } ? (double)unique.Count / labels.Length : null;
        var ideal = labels is null ? 0 : Dcg(labels.Select(label => label.Grade).OrderDescending().Take(variant.Top));
        return new PlaygroundColumn(variant, results, candidates.Count, recall,
            ideal > 0 ? Dcg(results.Select(result => result.Grade)) / ideal : null);
    }

    private async Task<IRetrievalBackend> BackendAsync(PlaygroundVariant variant, CancellationToken token)
    {
        if (!Offline || variant is { Chunking: null, Contextual: null })
            return (IRetrievalBackend?)services.GetService<PostgresRetrievalBackend>() ?? services.GetRequiredService<IRetrievalBackend>();

        var key = (variant.Chunking ?? "v1-heading-chars",
            variant.Contextual ?? config.GetValue("Features:ContextualRetrieval", false));
        var entry = _indexes.GetOrAdd(key, match => new Lazy<Task<OfflineKnowledgeIndex>>(async () =>
        {
            IDocumentChunker chunker = match.Item1 == StructureTokenChunker.Strategy
                ? new StructureTokenChunker(QwenChunkTokenizer.Load(TokenizerPath!)) : new MarkdownDocumentChunker();
            var index = new OfflineKnowledgeIndex(services.GetRequiredService<DocumentFolderResolver>(), chunker,
                match.Item2 ? new OfflineChunkContextGenerator() : null);
            await index.StartAsync(CancellationToken.None);
            return index;
        }));
        return await entry.Value.WaitAsync(token);
    }

    private static Dictionary<string, Relevance[]> LoadLabels()
    {
        var folder = Path.Join(AppContext.BaseDirectory, "EvaluationFixtures");
        var labels = JsonSerializer.Deserialize<Dictionary<string, Relevance[]>>(File.ReadAllText(Path.Join(folder, "golden-qrels-v1.json")), JsonSerializerOptions.Web)!;
        return File.ReadLines(Path.Join(folder, "golden.jsonl"))
            .Select(line => JsonSerializer.Deserialize<LabelQuestion>(line, JsonSerializerOptions.Web)!)
            .Where(row => labels.ContainsKey(row.Id))
            .GroupBy(row => row.Question, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => labels[group.First().Id], StringComparer.OrdinalIgnoreCase);
    }

    private static double Dcg(IEnumerable<int> grades) => grades.Select((grade, index) => (Math.Pow(2, grade) - 1) / Math.Log2(index + 2)).Sum();
    [GeneratedRegex(@"\s+(?:and|versus)\s+|[;?]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CompoundQuery();
    private sealed record LabelQuestion(string Id, string Question);
    private sealed record Relevance(string File, string Section, int Grade);
}
