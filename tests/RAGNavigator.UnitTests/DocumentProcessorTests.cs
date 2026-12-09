using Microsoft.Extensions.Logging;
using NSubstitute;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Services;
using Xunit;

namespace RAGNavigator.Tests;

public class DocumentProcessorTests : IDisposable
{
    private readonly IDocumentChunker _chunker = Substitute.For<IDocumentChunker>();
    private readonly IEmbeddingService _embeddingService = Substitute.For<IEmbeddingService>();
    private readonly ISearchIndexService _indexService = Substitute.For<ISearchIndexService>();
    private readonly ILogger<DocumentProcessor> _logger = Substitute.For<ILogger<DocumentProcessor>>();
    private readonly DocumentProcessor _processor;
    private readonly string _tempDir;

    private static readonly ReadOnlyMemory<float> FakeEmbedding = new float[] { 0.1f, 0.2f, 0.3f };

    public DocumentProcessorTests()
    {
        _processor = new DocumentProcessor(_chunker, _embeddingService, _indexService, _logger);
        _tempDir = Path.Join(Path.GetTempPath(), $"rag-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task IngestDocumentsAsync_FullPipeline_ChunksEmbeddsAndUploads()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "doc.md"), "# Title\n\n## Section\n\nContent here.");

        var chunks = new List<DocumentChunk>
        {
            MakeChunk("doc.md", "Section", "Content here.", 0)
        };
        _chunker.Chunk(Arg.Any<string>(), "doc.md", Arg.Any<string>()).Returns(chunks);
        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new List<ReadOnlyMemory<float>> { FakeEmbedding });

        // Act
        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert
        Assert.Equal(1, summary.ChunksIndexed);
        Assert.Equal(1, summary.FilesFound);
        Assert.Equal(1, summary.FilesProcessed);
        Assert.Equal(0, summary.FilesFailed);
        var provenance = Assert.Single(summary.Provenance);
        Assert.EndsWith("/doc.md", provenance.SourcePath, StringComparison.Ordinal);
        Assert.Equal(64, provenance.ContentHash.Length);
        await _indexService.Received(1).CreateOrUpdateIndexAsync(Arg.Any<CancellationToken>());
        await _indexService.Received(1).DeleteAllDocumentsAsync(Arg.Any<CancellationToken>());
        await _indexService.Received(1).UploadChunksAsync(
            Arg.Is<IReadOnlyList<DocumentChunk>>(c => c.Count == 1),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Visible<!-- hidden -->text", "Visibletext")]
    [InlineData("Visible<!-- unfinished", "Visible")]
    [InlineData("Visible<script>hidden</script>text", "Visibletext")]
    [InlineData("Visible<b>text</b>", "Visibletext")]
    [InlineData("Visible\u200B\u202Etext", "Visibletext")]
    [InlineData("Visible\U000E0061\U000E007Ftext", "Visibletext")]
    [InlineData("Visible\u034F\uFE0Ftext", "Visibletext")]
    [InlineData("Contact fixture@example.invalid", "Contact [redacted]")]
    [InlineData("Fixture number +1 202 555 0100", "Fixture number [redacted]")]
    public async Task IngestionScreensTextBeforePassingItToTheChunker(string original, string expected)
    {
        await File.WriteAllTextAsync(Path.Join(_tempDir, "fixture.md"), original);
        _chunker.Chunk(Arg.Any<string>(), "fixture.md", Arg.Any<string>()).Returns([]);

        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        Assert.Equal(0, summary.FilesFailed);
        _chunker.Received(1).Chunk(expected, "fixture.md", Arg.Any<string>());
    }

    [Fact]
    public async Task ADetectorVerdictStopsTheWholeDocumentBeforeEmbedding()
    {
        await File.WriteAllTextAsync(Path.Join(_tempDir, "fixture.md"), "Fixture source");
        _chunker.Chunk(Arg.Any<string>(), "fixture.md", Arg.Any<string>())
            .Returns([MakeChunk("fixture.md", "Example", "Fixture excerpt", 0)]);
        var detector = Substitute.For<IPromptAttackDetector>();
        detector.IsSuspicious("Fixture excerpt").Returns(true);
        var processor = new DocumentProcessor(_chunker, _embeddingService, _indexService, _logger,
            promptAttackDetector: detector);

        var summary = await processor.IngestDocumentsAsync([_tempDir]);

        Assert.Equal(0, summary.FilesFailed);
        Assert.Equal(1, summary.FilesQuarantined);
        Assert.Equal("heuristic_verdict", Assert.Single(summary.Quarantine).Reason);
        Assert.Equal(0, summary.ChunksIndexed);
        await _embeddingService.DidNotReceive().GenerateEmbeddingsAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RejectedSourcesNeverReachTheChunker()
    {
        await File.WriteAllBytesAsync(Path.Join(_tempDir, "invalid.md"), [0xff, 0xfd]);
        await File.WriteAllBytesAsync(Path.Join(_tempDir, "oversize.md"), new byte[2 * 1024 * 1024 + 1]);

        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        Assert.Equal(0, summary.FilesFailed);
        Assert.Equal(2, summary.FilesQuarantined);
        Assert.Equal(["invalid_utf8", "source_too_large"], summary.Quarantine.Select(item => item.Reason));
        Assert.Equal(0, summary.FilesProcessed);
        _chunker.DidNotReceive().Chunk(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task IngestDocumentsAsync_RecreatesIndexAfterClearingBeforeUpload()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "doc.md"), "# Title\n\n## Section\n\nContent here.");

        _chunker.Chunk(Arg.Any<string>(), "doc.md", Arg.Any<string>())
            .Returns(new List<DocumentChunk> { MakeChunk("doc.md", "Section", "Content here.", 0) });
        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new List<ReadOnlyMemory<float>> { FakeEmbedding });

        var callOrder = new List<string>();
        _indexService.DeleteAllDocumentsAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                callOrder.Add("delete");
                return Task.CompletedTask;
            });
        _indexService.CreateOrUpdateIndexAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                callOrder.Add("create");
                return Task.CompletedTask;
            });
        _indexService.UploadChunksAsync(Arg.Any<IReadOnlyList<DocumentChunk>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                callOrder.Add("upload");
                return Task.CompletedTask;
            });

        // Act
        await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert
        Assert.Equal(["delete", "create", "upload"], callOrder);
    }

    [Fact]
    public async Task IngestDocumentsAsync_MultipleFiles_ProcessesAll()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "a.md"), "# Doc A\n\nContent A.");
        await File.WriteAllTextAsync(Path.Join(_tempDir, "b.md"), "# Doc B\n\nContent B.");
        await File.WriteAllTextAsync(Path.Join(_tempDir, "c.txt"), "Plain text content.");

        _chunker.Chunk(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(ci =>
            {
                var fileName = (string)ci[1];
                return new List<DocumentChunk> { MakeChunk(fileName, "Section", "Content", 0) };
            });
        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var texts = (IReadOnlyList<string>)ci[0];
                return texts.Select(_ => FakeEmbedding).ToList();
            });

        // Act
        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert — should find all 3 files (.md and .txt)
        Assert.Equal(3, summary.ChunksIndexed);
        Assert.Equal(3, summary.FilesProcessed);
    }

    [Fact]
    public async Task IngestDocumentsAsync_FileChunkingFailure_SkipsFileAndContinues()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "bad.md"), "# Bad\n\nBroken content.");
        await File.WriteAllTextAsync(Path.Join(_tempDir, "good.md"), "# Good\n\nUseful content.");

        _chunker.Chunk(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(ci =>
            {
                var fileName = (string)ci[1];
                if (fileName == "bad.md")
                    throw new InvalidDataException("Cannot chunk file.");

                return new List<DocumentChunk> { MakeChunk(fileName, "Section", "Content", 0) };
            });

        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new List<ReadOnlyMemory<float>> { FakeEmbedding });

        // Act
        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert
        Assert.Equal(2, summary.FilesFound);
        Assert.Equal(1, summary.FilesProcessed);
        Assert.Equal(1, summary.FilesFailed);
        Assert.Equal(1, summary.ChunksIndexed);
        await _indexService.Received(1).UploadChunksAsync(
            Arg.Is<IReadOnlyList<DocumentChunk>>(chunks => chunks.Count == 1 && chunks[0].FileName == "good.md"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IngestDocumentsAsync_AllFilesFail_SkipsEmptyUpload()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "bad.md"), "# Bad\n\nBroken content.");

        _chunker.Chunk(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ => throw new InvalidDataException("Cannot chunk file."));

        // Act
        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert
        Assert.Equal(1, summary.FilesFound);
        Assert.Equal(0, summary.FilesProcessed);
        Assert.Equal(1, summary.FilesFailed);
        Assert.Equal(0, summary.ChunksIndexed);
        await _embeddingService.DidNotReceive().GenerateEmbeddingsAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
        await _indexService.DidNotReceive().UploadChunksAsync(
            Arg.Any<IReadOnlyList<DocumentChunk>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IngestDocumentsAsync_EmptyFolder_ReturnsZero()
    {
        // Arrange — empty temp directory, no files

        // Act
        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert
        Assert.Equal(0, summary.ChunksIndexed);
        Assert.Equal(0, summary.FilesFound);
        await _indexService.DidNotReceive().CreateOrUpdateIndexAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IngestDocumentsAsync_NonexistentFolder_ReturnsZero()
    {
        // Arrange
        var missing = Path.Join(_tempDir, "does-not-exist");

        // Act
        var summary = await _processor.IngestDocumentsAsync([missing]);

        // Assert
        Assert.Equal(0, summary.ChunksIndexed);
        Assert.Equal(1, summary.FoldersRequested);
    }

    [Fact]
    public async Task IngestDocumentsAsync_EmbeddingBatching_SendsBatchesOf16()
    {
        // Arrange — create 20 files so we get 20 chunks (exceeds batch size of 16)
        for (var i = 0; i < 20; i++)
            await File.WriteAllTextAsync(Path.Join(_tempDir, $"doc{i:D2}.md"), $"# Doc {i}\n\nContent {i}.");

        _chunker.Chunk(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(ci =>
            {
                var fileName = (string)ci[1];
                return new List<DocumentChunk> { MakeChunk(fileName, "Section", "Content", 0) };
            });
        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var texts = (IReadOnlyList<string>)ci[0];
                return texts.Select(_ => FakeEmbedding).ToList();
            });

        // Act
        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert — 20 chunks total, should be 2 batches (16 + 4)
        Assert.Equal(20, summary.ChunksIndexed);
        await _embeddingService.Received(2).GenerateEmbeddingsAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IngestDocumentsAsync_SetsEmbeddingsOnChunks()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "embed.md"), "# Embed Test\n\nSome content.");

        var chunk = MakeChunk("embed.md", "Section", "Some content.", 0);
        _chunker.Chunk(Arg.Any<string>(), "embed.md", Arg.Any<string>())
            .Returns(new List<DocumentChunk> { chunk });

        var embedding = new ReadOnlyMemory<float>(new float[] { 1.0f, 2.0f, 3.0f });
        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new List<ReadOnlyMemory<float>> { embedding });

        // Act
        await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert — the chunk should have its embedding set
        Assert.NotNull(chunk.Embedding);
        Assert.Equal(embedding.ToArray(), chunk.Embedding.Value.ToArray());
    }

    [Fact]
    public async Task IngestDocumentsAsync_EmbeddingCountMismatch_Throws()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "bad.md"), "# Bad\n\nContent.");

        _chunker.Chunk(Arg.Any<string>(), "bad.md", Arg.Any<string>())
            .Returns(new List<DocumentChunk> { MakeChunk("bad.md", "Section", "Content", 0) });
        // Return wrong number of embeddings
        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new List<ReadOnlyMemory<float>>()); // 0 instead of 1

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _processor.IngestDocumentsAsync([_tempDir]));
    }

    [Fact]
    public async Task IngestDocumentsAsync_CancellationRequested_ThrowsOperationCanceled()
    {
        // Arrange
        await File.WriteAllTextAsync(Path.Join(_tempDir, "cancel.md"), "# Cancel\n\nContent.");
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel immediately

        _chunker.Chunk(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(new List<DocumentChunk> { MakeChunk("cancel.md", "Section", "Content", 0) });

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => _processor.IngestDocumentsAsync([_tempDir], cts.Token));
    }

    [Fact]
    public async Task IngestDocumentsAsync_InvalidCharactersInDocument_ProcessedWithoutError()
    {
        // Arrange — content with unicode, null bytes, and special characters
        var content = "# Special Chars\n\n" +
                      "Contains emoji: \ud83d\ude80\ud83c\udf1f\n" +
                      "Unicode: \u00e9\u00e8\u00ea\u00eb \u00fc\u00f6\u00e4 \u4f60\u597d \u0410\u0411\u0412\n" +
                      "Control chars: \t\r\n" +
                      "Symbols: \u00a9 \u00ae \u2122 \u00b0 \u00b1 \u2260 \u2264 \u2265\n" +
                      "Zero-width: \u200b\u200c\u200d\ufeff\n" +
                      "Backslash paths: C:\\Users\\test\\file.md\n" +
                      "Angle brackets: <script>alert('xss')</script>\n";

        await File.WriteAllTextAsync(Path.Join(_tempDir, "special.md"), content);

        _chunker.Chunk(Arg.Any<string>(), "special.md", Arg.Any<string>())
            .Returns(new List<DocumentChunk> { MakeChunk("special.md", "Special Chars", content, 0) });
        _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new List<ReadOnlyMemory<float>> { FakeEmbedding });

        // Act — should not throw
        var summary = await _processor.IngestDocumentsAsync([_tempDir]);

        // Assert
        Assert.Equal(1, summary.ChunksIndexed);
        _chunker.Received(1).Chunk(Arg.Is<string>(s => s.Contains("\ud83d\ude80")), "special.md", Arg.Any<string>());
    }

    [Fact]
    public async Task IngestDocumentsAsync_MultipleFolders_AggregatesFiles()
    {
        // Arrange — two separate folders
        var dir2 = Path.Join(Path.GetTempPath(), $"rag-test2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir2);

        try
        {
            await File.WriteAllTextAsync(Path.Join(_tempDir, "a.md"), "# A\n\nContent A.");
            await File.WriteAllTextAsync(Path.Join(dir2, "b.md"), "# B\n\nContent B.");

            _chunker.Chunk(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
                .Returns(ci =>
                {
                    var fileName = (string)ci[1];
                    return new List<DocumentChunk> { MakeChunk(fileName, "Section", "Content", 0) };
                });
            _embeddingService.GenerateEmbeddingsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
                .Returns(ci =>
                {
                    var texts = (IReadOnlyList<string>)ci[0];
                    return texts.Select(_ => FakeEmbedding).ToList();
                });

            // Act
            var summary = await _processor.IngestDocumentsAsync([_tempDir, dir2]);

            // Assert
            Assert.Equal(2, summary.ChunksIndexed);
            Assert.Equal(2, summary.FoldersRequested);
        }
        finally
        {
            if (Directory.Exists(dir2))
                Directory.Delete(dir2, recursive: true);
        }
    }

    private static DocumentChunk MakeChunk(string fileName, string section, string content, int index)
    {
        return new DocumentChunk
        {
            ChunkId = $"{fileName}_{section}_{index}",
            DocumentId = "doc-test",
            DocumentTitle = Path.GetFileNameWithoutExtension(fileName),
            FileName = fileName,
            Section = section,
            ChunkIndex = index,
            Content = content
        };
    }
}
