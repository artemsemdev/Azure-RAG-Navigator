using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Services;

namespace RAGNavigator.Knowledge.Search.Offline;

public sealed partial class OfflineKnowledgeIndex(
    DocumentFolderResolver folders, IDocumentChunker chunker, IChunkContextGenerator? contextGenerator = null, ILogger<OfflineKnowledgeIndex>? logger = null,
    IPromptAttackDetector? promptAttackDetector = null, IPiiContentSanitizer? piiSanitizer = null) :
    IHostedService, ISearchIndexService, IRetrievalBackend, IRetrievalService, IMcpKnowledgeReader, IDocumentChunkReader
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "do", "does", "during", "for", "how", "in", "is", "it",
        "of", "on", "our", "the", "to", "was", "we", "what", "why", "with",
    };

    private IndexedChunk[] _chunks = [];
    private Dictionary<string, int> _frequency = new(StringComparer.Ordinal);
    private double _averageLength = 1;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var resolution = folders.ResolveFolders();
        if (resolution.Error is not null)
            throw new InvalidOperationException(resolution.Error);

        var chunks = new List<IndexedChunk>();
        var files = resolution.Folders.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder))
            .Where(path => Path.GetExtension(path) is ".md" or ".txt")
            .Order(StringComparer.Ordinal)
            .Select(path => new FileInfo(path));
        foreach (var file in files)
        {
            var screened = await IngestionContentPolicy.ReadAsync(file.FullName, logger, cancellationToken, piiSanitizer);
            if (screened.Text is not { } text)
                continue;
            var title = text.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal));
            var documentChunks = chunker.Chunk(text, file.Name, title is null ? Path.GetFileNameWithoutExtension(file.Name) : title[2..]);
            if (IngestionContentPolicy.RejectSuspiciousChunks(documentChunks, promptAttackDetector, file.FullName, screened.SourceHash, logger))
                continue;
            foreach (var chunk in documentChunks)
            {
                if (contextGenerator is not null)
                    chunk.ContextualText = (await contextGenerator.GenerateAsync(text, chunk, cancellationToken)).Text;
                chunks.Add(IndexChunk(chunk));
            }
        }

        _chunks = chunks.ToArray();
        _averageLength = chunks.Count == 0 ? 1 : Math.Max(1, chunks.Average(chunk => chunk.Length));
        _frequency = chunks.SelectMany(chunk => chunk.Terms.Keys).GroupBy(term => term, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<RetrievalPage> RetrieveAsync(RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var terms = Terms(query.Text).Distinct(StringComparer.Ordinal).ToArray();
        var filtered = _chunks
            .Where(item => Visible(item.Chunk, query.PublicOnly ? [] : query.CallerGroups))
            .Where(item => query.SourceIds.Count == 0 || query.SourceIds.Contains(item.Chunk.DocumentId, StringComparer.Ordinal))
            .Where(item => query.DocTypes.Count == 0 || query.DocTypes.Contains(item.Chunk.DocType, StringComparer.Ordinal))
            .Where(item => query.IncludeSuperseded || item.Chunk.Status != "superseded").ToArray();
        var keywords = query.Mode == "vector" ? [] : Rank(filtered, item => Score(item, terms));
        var vectors = query.Mode is "vector" or "hybrid"
            ? Rank(filtered, item => Cosine(item.Chunk.Embedding!.Value.Span, query.Embedding.Span)) : [];
        var ranked = query.Mode switch
        {
            "vector" => vectors,
            "hybrid" => keywords.Select((item, index) => (item.Chunk, Score: 1d / (61 + index)))
                .Concat(vectors.Select((item, index) => (item.Chunk, Score: 1d / (61 + index))))
                .GroupBy(item => item.Chunk.ChunkId, StringComparer.Ordinal)
                .Select(group => new RetrievalResult { Chunk = group.First().Chunk, Score = group.Sum(item => item.Score) })
                .OrderByDescending(item => item.Score).ThenBy(item => item.Chunk.ChunkId, StringComparer.Ordinal).ToArray(),
            _ => keywords
        };

        return Task.FromResult(new RetrievalPage(ranked.Take(query.Limit).ToArray(), ranked.Length));
    }

    private static RetrievalResult[] Rank(IndexedChunk[] chunks, Func<IndexedChunk, double> score) => chunks
        .Select(item => new RetrievalResult { Chunk = item.Chunk, Score = score(item) })
        .Where(item => item.Score > 0).OrderByDescending(item => item.Score)
        .ThenBy(item => item.Chunk.ChunkId, StringComparer.Ordinal).ToArray();

    private static double Cosine(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double dot = 0, leftLength = 0, rightLength = 0;
        for (var index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            dot += left[index] * right[index];
            leftLength += left[index] * left[index];
            rightLength += right[index] * right[index];
        }
        return leftLength <= 0 || rightLength <= 0 ? 0 : dot / Math.Sqrt(leftLength * rightLength);
    }

    private static IndexedChunk IndexChunk(DocumentChunk chunk)
    {
        var text = $"{chunk.DocumentTitle} {chunk.Section} {chunk.GetIndexText()}";
        var terms = Terms(text);
        chunk.Embedding = OfflineKnowledgeRegistration.OfflineEmbeddings.Embed(text);
        return new IndexedChunk(chunk, terms.GroupBy(term => term, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal), terms.Length);
    }

    private double Score(IndexedChunk item, string[] terms)
    {
        const double k1 = 1.2;
        const double b = 0.75;
        var lengthFactor = k1 * (1 - b + b * item.Length / _averageLength);
        var score = 0.0;
        foreach (var term in terms.Where(item.Terms.ContainsKey))
        {
            var frequency = item.Terms[term];
            var documents = _frequency[term];
            var idf = Math.Log(1 + (_chunks.Length - documents + 0.5) / (documents + 0.5));
            score += idf * frequency * (k1 + 1) / (frequency + lengthFactor);
        }

        return score;
    }

    public async Task<IReadOnlyList<RetrievalResult>> SearchAsync(
        string query, ReadOnlyMemory<float> queryEmbedding, int topK = 5, CancellationToken cancellationToken = default) =>
        (await RetrieveAsync(new RetrievalQuery(query, queryEmbedding, topK), cancellationToken)).Results;

    public Task<GetChunkOutput?> FetchChunkAsync(GetChunkInput request, CancellationToken cancellationToken, IReadOnlyList<string>? callerGroups = null)
    {
        var visible = _chunks.Select(item => item.Chunk).Where(chunk => Visible(chunk, callerGroups));
        var target = visible.FirstOrDefault(chunk => chunk.ChunkId == request.ChunkId);
        if (target is null)
            return Task.FromResult<GetChunkOutput?>(null);

        var expanded = visible
            .Where(chunk => chunk.DocumentId == target.DocumentId && chunk.ChunkId != target.ChunkId)
            .Where(chunk => request.Expand switch
            {
                "parent" => chunk.Section == target.Section,
                "neighbors" => Math.Abs(chunk.ChunkIndex - target.ChunkIndex) <= 1,
                _ => false,
            })
            .OrderBy(chunk => chunk.ChunkIndex).Take(10).Select(ToHit).ToArray();
        return Task.FromResult<GetChunkOutput?>(new GetChunkOutput(ToHit(target), expanded));
    }

    public Task<ListDocumentsOutput> ListDocumentsAsync(
        IReadOnlyList<string> docTypes, int limit, string afterSourceId, CancellationToken cancellationToken, string? query = null, IReadOnlyList<string>? callerGroups = null)
    {
        var page = _chunks.Select(item => item.Chunk).Where(chunk => Visible(chunk, callerGroups))
            .Where(chunk => string.CompareOrdinal(chunk.DocumentId, afterSourceId) > 0 &&
                (docTypes.Count == 0 || docTypes.Contains(chunk.DocType, StringComparer.Ordinal)) &&
                (string.IsNullOrEmpty(query) || chunk.DocumentTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    chunk.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(chunk => chunk.DocumentId, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Take(limit + 1).Select(group =>
            {
                var chunk = group.First();
                return new KnowledgeDocument(chunk.DocumentId, chunk.FileName, chunk.DocumentTitle,
                    RetrievalContractMapping.DocTypeForContract(chunk.DocType), chunk.Status, group.Count(), DateTime.UnixEpoch);
            }).ToArray();

        return Task.FromResult(new ListDocumentsOutput(page.Take(limit).ToArray(), page.Length > limit ? page[limit - 1].SourceId : null));
    }

    public async Task<IReadOnlyList<SourceDocument>> GetIndexedDocumentsAsync(CancellationToken cancellationToken = default)
    {
        var documents = await ListDocumentsAsync([], int.MaxValue - 1, string.Empty, cancellationToken);
        return documents.Documents.Select(document => new SourceDocument
        {
            DocumentId = document.SourceId,
            FileName = document.FileName,
            Title = document.Title,
            ChunkCount = document.ChunkCount,
        }).ToArray();
    }

    public Task<IReadOnlyList<Interfaces.IndexedChunk>> ReadAsync(string sourceId, CancellationToken cancellationToken = default) =>
        ReadCore(sourceId, publicOnly: false);

    private Task<IReadOnlyList<Interfaces.IndexedChunk>> ReadCore(string sourceId, bool publicOnly, IReadOnlyList<string>? callerGroups = null) =>
        Task.FromResult<IReadOnlyList<Interfaces.IndexedChunk>>(_chunks.Select(item => item.Chunk)
            .Where(chunk => chunk.DocumentId == sourceId && (!publicOnly || Visible(chunk, callerGroups))).OrderBy(chunk => chunk.ChunkIndex)
            .Select(chunk => new Interfaces.IndexedChunk(chunk.ChunkId, chunk.ChunkIndex, chunk.Section, chunk.Content)).ToArray());

    public Task<IReadOnlyList<Interfaces.IndexedChunk>> ReadVisibleAsync(string sourceId, IReadOnlyList<string> callerGroups, CancellationToken cancellationToken = default) =>
        ReadCore(sourceId, publicOnly: true, callerGroups);

    public Task CreateOrUpdateIndexAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task UploadChunksAsync(IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("The offline index is loaded from the local corpus at startup."));

    public Task DeleteAllDocumentsAsync(CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("The offline index is read-only."));

    private static bool Visible(DocumentChunk chunk, IReadOnlyList<string>? callerGroups) =>
        chunk.AclGroups.Count == 0 || callerGroups is not null &&
        chunk.AclGroups.Any(group => callerGroups.Contains(group, StringComparer.Ordinal));

    private static ChunkHit ToHit(DocumentChunk chunk) =>
        new RetrievalResult { Chunk = chunk, Score = 0 }.ToChunkHit(chunk.DocType,
            RetrievalContractMapping.GetSectionPath(chunk.DocumentTitle, chunk.Section));

    internal static string[] Terms(string text) => Word().Matches(text.ToLowerInvariant())
        .Select(match => match.Value).Where(term => !StopWords.Contains(term)).Select(term =>
            term.Length > 4 && term.EndsWith('s') ? term[..^1] : term).ToArray();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    private sealed record IndexedChunk(DocumentChunk Chunk, IReadOnlyDictionary<string, int> Terms, int Length);
}
