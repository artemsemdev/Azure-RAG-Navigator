using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Observability;
using RAGNavigator.Knowledge.Services.Chunking;

namespace RAGNavigator.Knowledge.Services;

/// <summary>
/// Orchestrates the document ingestion pipeline:
/// read files → chunk → embed → index.
/// </summary>
public sealed class DocumentProcessor
{
    private readonly IDocumentChunker _chunker;
    private readonly IEmbeddingService _embeddingService;
    private readonly ISearchIndexService _indexService;
    private readonly ILogger<DocumentProcessor> _logger;
    private readonly IIncrementalSearchIndex? _incremental;
    private readonly IChunkContextGenerator? _contextGenerator;
    private readonly IChunkContextCache? _contextCache;
    private readonly IPromptAttackDetector? _promptAttackDetector;
    private readonly IPiiContentSanitizer? _piiSanitizer;

    // Azure OpenAI embeddings API supports batches of up to 16 inputs
    private const int EmbeddingBatchSize = 16;

    public DocumentProcessor(
        IDocumentChunker chunker,
        IEmbeddingService embeddingService,
        ISearchIndexService indexService,
        ILogger<DocumentProcessor> logger,
        IIncrementalSearchIndex? incremental = null,
        IChunkContextGenerator? contextGenerator = null,
        IChunkContextCache? contextCache = null,
        IPromptAttackDetector? promptAttackDetector = null,
        IPiiContentSanitizer? piiSanitizer = null)
    {
        _chunker = chunker;
        _embeddingService = embeddingService;
        _indexService = indexService;
        _logger = logger;
        _incremental = incremental;
        _contextGenerator = contextGenerator;
        _contextCache = contextCache;
        _promptAttackDetector = promptAttackDetector;
        _piiSanitizer = piiSanitizer;
    }

    public Task<IngestionSummary> IngestDocumentsAsync(
        IReadOnlyList<string> folderPaths, CancellationToken cancellationToken = default) =>
        IngestDocumentsAsync(folderPaths, reportProgress: null, cancellationToken);

    public async Task<IngestionSummary> IngestDocumentsAsync(
        IReadOnlyList<string> folderPaths, Action<IngestionProgress>? reportProgress, CancellationToken cancellationToken)
    {
        var totalStopwatch = Stopwatch.StartNew();
        using var activity = RagTelemetry.StartActivity("rag.ingestion");

        activity?.SetTag("rag.folders_requested", folderPaths.Count);

        try
        {
            var files = new List<string>();
            var completeCorpus = folderPaths.Count != 0;
            foreach (var folderPath in folderPaths)
            {
                if (!Directory.Exists(folderPath))
                {
                    completeCorpus = false;
                    _logger.LogWarning("Folder not found, skipping: {FolderPath}", folderPath);
                    continue;
                }

                _logger.LogInformation("Scanning {FolderPath}", folderPath);
                files.AddRange(Directory.GetFiles(folderPath, "*.md"));
                files.AddRange(Directory.GetFiles(folderPath, "*.txt"));
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);

            if (files.Count == 0 && (_incremental is null || !completeCorpus))
            {
                _logger.LogWarning("No .md or .txt files found in any configured folder");
                var emptySummary = new IngestionSummary
                {
                    FoldersRequested = folderPaths.Count,
                    FilesFound = 0,
                    FilesProcessed = 0,
                    ChunksIndexed = 0,
                    FilesFailed = 0
                };

                totalStopwatch.Stop();
                RagTelemetry.RecordIngestion(emptySummary, totalStopwatch.Elapsed.TotalMilliseconds);
                activity?.SetStatus(ActivityStatusCode.Ok);
                return emptySummary;
            }

            activity?.SetTag("rag.files_found", files.Count);

            _logger.LogInformation("Found {FileCount} files to process across {FolderCount} folders",
                files.Count, folderPaths.Count);

            IndexManifest? manifest = null;
            if (_incremental is not null)
            {
                manifest = await _incremental.ReadManifestAsync(cancellationToken);
            }
            else
            {
                await _indexService.DeleteAllDocumentsAsync(cancellationToken);
                await _indexService.CreateOrUpdateIndexAsync(cancellationToken);
            }

            var allChunks = new List<DocumentChunk>();
            var changes = new List<IndexedDocumentUpdate>();
            var seenSources = new HashSet<string>(StringComparer.Ordinal);
            var skipped = 0;
            var contextCalls = 0;
            long contextInputTokens = 0;
            long contextOutputTokens = 0;

            var filesProcessed = 0;
            var filesFailed = 0;
            var filesQuarantined = 0;
            var quarantine = new List<QuarantinedDocument>();
            var provenance = new List<IndexedDocumentProvenance>();
            reportProgress?.Invoke(new(files.Count, filesProcessed, filesFailed));

            foreach (var filePath in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var fileName = Path.GetFileName(filePath);
                var failuresBeforeFile = filesFailed;
                var sourceId = MarkdownDocumentChunker.GenerateDocumentId(fileName);
                try
                {
                    if (manifest is not null && !seenSources.Add(sourceId))
                        throw new InvalidDataException("A document with this source name was already found.");

                    var screened = await IngestionContentPolicy.ReadAsync(filePath, _logger, cancellationToken, _piiSanitizer);
                    if (screened.Text is not { } content)
                    {
                        if (manifest is not null && manifest.ContentHashes.ContainsKey(sourceId))
                            changes.Add(new IndexedDocumentUpdate(sourceId, IngestionContentPolicy.Version + "-quarantined", []));
                        filesQuarantined++;
                        if (quarantine.Count < 100)
                            quarantine.Add(new(fileName, screened.RejectionReason!, screened.SourceHash));
                        continue;
                    }
                    var documentHash = ComputeHash(content);
                    string? hash = null;
                    if (manifest is not null)
                    {
                        var hashInput = _chunker is StructureTokenChunker structure
                            ? structure.CacheIdentity + "\n" + content
                            : content;
                        if (_contextGenerator is not null)
                            hashInput = _contextGenerator.PromptVersion + "\n" + hashInput;
                        hash = ComputeHash(IngestionContentPolicy.Version + "\nacl-v1\n" + screened.SourceHash + "\n" + hashInput);
                        if (manifest.ContentHashes.TryGetValue(sourceId, out var existingHash)
                            && string.Equals(hash, existingHash, StringComparison.Ordinal))
                        {
                            skipped++;
                            filesProcessed++;
                            reportProgress?.Invoke(new(files.Count, filesProcessed, filesFailed));
                            continue;
                        }
                    }

                    var title = ExtractTitle(content, fileName);

                    _logger.LogInformation("Chunking {FileName} ({Length} chars)", fileName, content.Length);

                    var chunks = _chunker.Chunk(content, fileName, title);
                    if (IngestionContentPolicy.RejectSuspiciousChunks(chunks, _promptAttackDetector, filePath, screened.SourceHash, _logger))
                    {
                        if (hash is not null)
                            changes.Add(new IndexedDocumentUpdate(sourceId, IngestionContentPolicy.Version + "-quarantined", []));
                        filesQuarantined++;
                        if (quarantine.Count < 100)
                            quarantine.Add(new(fileName, "heuristic_verdict", screened.SourceHash));
                        continue;
                    }
                    if (_contextGenerator is not null)
                    {
                        foreach (var chunk in chunks)
                        {
                            var generated = await GetChunkContextAsync(content, documentHash, chunk, cancellationToken);
                            chunk.ContextualText = generated.Text;
                            contextCalls += generated.ModelCalls;
                            contextInputTokens += generated.InputTokens;
                            contextOutputTokens += generated.OutputTokens;
                        }
                    }

                    if (screened.SourceHash is { } sourceHash)
                        provenance.Add(await IngestionProvenance.ReadAsync(filePath, sourceHash, cancellationToken));
                    allChunks.AddRange(chunks);
                    if (hash is not null)
                        changes.Add(new IndexedDocumentUpdate(sourceId, hash, chunks));
                    filesProcessed++;

                    _logger.LogInformation("Produced {ChunkCount} chunks from {FileName}", chunks.Count, fileName);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (IOException ex)
                {
                    RecordFileProcessingFailure(ex, fileName, ref filesFailed);
                }
                catch (UnauthorizedAccessException ex)
                {
                    RecordFileProcessingFailure(ex, fileName, ref filesFailed);
                }
                catch (InvalidDataException ex)
                {
                    RecordFileProcessingFailure(ex, fileName, ref filesFailed);
                }
                catch (FormatException ex)
                {
                    if (manifest is not null && manifest.ContentHashes.ContainsKey(sourceId))
                        changes.Add(new IndexedDocumentUpdate(sourceId, "acl-v1-invalid", []));
                    RecordFileProcessingFailure(ex, fileName, ref filesFailed);
                }
                catch (NotSupportedException ex)
                {
                    RecordFileProcessingFailure(ex, fileName, ref filesFailed);
                }
                catch (ArgumentException ex)
                {
                    RecordFileProcessingFailure(ex, fileName, ref filesFailed);
                }
                reportProgress?.Invoke(new(files.Count, filesProcessed, filesFailed,
                    failuresBeforeFile != filesFailed ? fileName : null));
            }

            // Generate embeddings in batches
            _logger.LogInformation("Generating embeddings for {ChunkCount} chunks", allChunks.Count);

            for (var i = 0; i < allChunks.Count; i += EmbeddingBatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var batch = allChunks.Skip(i).Take(EmbeddingBatchSize).ToList();
                var texts = batch.Select(c => c.GetIndexText()).ToList();

                var embeddings = await _embeddingService.GenerateEmbeddingsAsync(texts, cancellationToken);

                if (embeddings.Count != batch.Count)
                    throw new InvalidOperationException(
                        $"Embedding API returned {embeddings.Count} results for {batch.Count} inputs. " +
                        "Some inputs may have been filtered or rejected.");

                for (var j = 0; j < batch.Count; j++)
                {
                    batch[j].Embedding = embeddings[j];
                }

                _logger.LogInformation("Generated embeddings for batch {BatchStart}-{BatchEnd} of {Total}",
                    i + 1, Math.Min(i + EmbeddingBatchSize, allChunks.Count), allChunks.Count);
            }

            if (manifest is not null)
            {
                await _incremental!.ApplyAsync(manifest.Revision, changes, completeCorpus ? seenSources : null, cancellationToken);
                RagTelemetry.RecordIncrementalIndexing(skipped, allChunks.Count);
            }
            else if (allChunks.Count > 0)
            {
                _logger.LogInformation("Uploading {ChunkCount} chunks to search index", allChunks.Count);
                await _indexService.UploadChunksAsync(allChunks, cancellationToken);
            }
            else
            {
                _logger.LogWarning("No chunks produced from {FileCount} discovered files", files.Count);
            }

            _logger.LogInformation("Ingestion complete. {ChunkCount} chunks indexed from {FileCount} files",
                allChunks.Count, files.Count);

            if (_contextGenerator is not null)
            {
                _logger.LogInformation(
                    "Context generation used {ModelCalls} model calls, {InputTokens} input tokens and {OutputTokens} output tokens",
                    contextCalls, contextInputTokens, contextOutputTokens);
                activity?.SetTag("rag.context.model_calls", contextCalls);
                activity?.SetTag("rag.context.input_tokens", contextInputTokens);
                activity?.SetTag("rag.context.output_tokens", contextOutputTokens);
            }

            var summary = new IngestionSummary
            {
                FoldersRequested = folderPaths.Count,
                FilesFound = files.Count,
                FilesProcessed = filesProcessed,
                ChunksIndexed = allChunks.Count,
                FilesFailed = filesFailed,
                FilesQuarantined = filesQuarantined,
                Quarantine = quarantine.AsReadOnly(),
                Provenance = provenance.AsReadOnly()
            };

            totalStopwatch.Stop();
            RagTelemetry.RecordIngestion(summary, totalStopwatch.Elapsed.TotalMilliseconds);
            activity?.SetTag("rag.files_processed", summary.FilesProcessed);
            activity?.SetTag("rag.chunks_indexed", summary.ChunksIndexed);
            activity?.SetStatus(ActivityStatusCode.Ok);

            return summary;
        }
        catch (Exception ex)
        {
            totalStopwatch.Stop();
            RagTelemetry.RecordIngestionError(totalStopwatch.Elapsed.TotalMilliseconds, ex.GetType().Name);
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }
    }

    private static string ComputeHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task<GeneratedChunkContext> GetChunkContextAsync(
        string content, string documentHash, DocumentChunk chunk, CancellationToken cancellationToken)
    {
        var key = new ChunkContextKey(documentHash, ComputeHash(chunk.GetIndexText()), _contextGenerator!.PromptVersion);
        if (_contextCache is not null && await _contextCache.FindAsync(key, cancellationToken) is { } cached)
            return new GeneratedChunkContext(cached);

        var generated = await _contextGenerator.GenerateAsync(content, chunk, cancellationToken);
        if (_contextCache is not null)
            await _contextCache.SaveAsync(key, generated.Text, cancellationToken);

        return generated;
    }

    private void RecordFileProcessingFailure(Exception ex, string fileName, ref int filesFailed)
    {
        filesFailed++;
        _logger.LogError(ex, "Failed to process {FileName}; skipping file", fileName);
    }

    private static string ExtractTitle(string content, string fileName)
    {
        // Try to extract title from first # heading
        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                return trimmed[2..].Trim();
        }

        // Fall back to file name without extension
        return Path.GetFileNameWithoutExtension(fileName)
            .Replace('-', ' ')
            .Replace('_', ' ');
    }
}
