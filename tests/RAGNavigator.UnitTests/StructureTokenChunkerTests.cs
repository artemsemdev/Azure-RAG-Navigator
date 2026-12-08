using System.Text;
using Microsoft.ML.Tokenizers;
using RAGNavigator.Knowledge.Services.Chunking;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class StructureTokenChunkerTests
{
    [Fact]
    public void KeepsFencesTablesAndNestedContextIntact()
    {
        const string fenced = """
            ```bash
            # This is not a heading
            echo a very long shell command used to demonstrate that a fence is preserved from its opening line to its closing line
            ```
            """;
        const string table = """
            | Region | Recovery |
            | --- | --- |
            | Primary | Restore from the latest backup and verify application state |
            | Standby | Confirm replica readiness and update the operations channel |
            """;
        var text = """
            ---
            title: Platform Guide
            docType: guide
            ---
            # Platform Guide

            ## Recovery
            ### Failover

            """ + "\n" + fenced + "\n\n" + table + "\n\n" + string.Join(' ', Enumerable.Repeat("Long prose follows.", 80));

        var chunker = new StructureTokenChunker(ByteTokenizer(), target: 120, overlap: 12);
        var chunks = chunker.Chunk(text, "guide-platform.md", "Fallback");

        Assert.Contains(chunks, chunk => chunk.Content.Contains(fenced, StringComparison.Ordinal));
        Assert.Contains(chunks, chunk => chunk.Content.Contains(table, StringComparison.Ordinal));
        Assert.All(chunks, chunk =>
        {
            Assert.Equal(["Platform Guide", "Recovery", "Failover"], chunk.SectionPath);
            Assert.StartsWith("Platform Guide › Recovery › Failover", chunk.IndexedText, StringComparison.Ordinal);
            Assert.DoesNotContain("docType:", chunk.Content, StringComparison.Ordinal);
            Assert.NotNull(chunk.ParentId);
            Assert.NotNull(chunk.ParentText);
        });
        Assert.True(chunks.Count > 4);
        Assert.Equal(chunks[1].ChunkId, chunks[0].NextChunkId);
        Assert.Equal(chunks[0].ChunkId, chunks[1].PreviousChunkId);
    }

    [Fact]
    [Trait("Category", "LocalModel")]
    public void LoadsTheRealPinnedQwenTokenizer()
    {
        var path = Environment.GetEnvironmentVariable("RAGNAV_TEST_TOKENIZER");
        if (path is null)
            return;

        var tokenizer = QwenChunkTokenizer.Load(path);
        var text = "The engineering team runs PostgreSQL across two regions.";
        Assert.InRange(tokenizer.CountTokens(text), 5, 14);
        Assert.True(tokenizer.CountTokens("跨区域故障转移") > 1);
    }

    private static TiktokenTokenizer ByteTokenizer()
    {
        var ranks = string.Join('\n', Enumerable.Range(0, 256).Select(value =>
            FormattableString.Invariant($"{Convert.ToBase64String([(byte)value])} {value}"))) + "\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(ranks));
        return TiktokenTokenizer.Create(stream, preTokenizer: null, normalizer: null);
    }
}
