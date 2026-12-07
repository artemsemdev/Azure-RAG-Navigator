using System.Text.Json;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Models;
using Xunit;

namespace RAGNavigator.UnitTests;

public sealed class ContractExamplesTests
{
    [Theory]
    [InlineData("mcp-tools/get_chunk.input/neighbors.json", typeof(GetChunkInput))]
    [InlineData("mcp-tools/get_chunk.output/neighbors.json", typeof(GetChunkOutput))]
    [InlineData("mcp-tools/list_documents.input/adrs.json", typeof(ListDocumentsInput))]
    [InlineData("mcp-tools/list_documents.output/adrs.json", typeof(ListDocumentsOutput))]
    [InlineData("mcp-tools/search_knowledge_base.input/basic.json", typeof(SearchKnowledgeBaseInput))]
    [InlineData("mcp-tools/search_knowledge_base.input/filtered.json", typeof(SearchKnowledgeBaseInput))]
    [InlineData("mcp-tools/search_knowledge_base.output/basic.json", typeof(SearchKnowledgeBaseOutput))]
    [InlineData("run-events/01-run-started.json", typeof(RunEvent))]
    [InlineData("run-events/02-node-started.json", typeof(RunEvent))]
    [InlineData("run-events/03-retrieval-results.json", typeof(RunEvent))]
    [InlineData("run-events/04-node-completed.json", typeof(RunEvent))]
    [InlineData("run-events/05-token.json", typeof(RunEvent))]
    [InlineData("run-events/06-citations.json", typeof(RunEvent))]
    [InlineData("run-events/07-run-completed.json", typeof(RunEvent))]
    [InlineData("run-events/08-run-failed.json", typeof(RunEvent))]
    [InlineData("schemas/problem/rate-limited.json", typeof(ContractProblem))]
    [InlineData("schemas/run-request/minimal.json", typeof(RunRequest))]
    [InlineData("schemas/run-request/with-filters.json", typeof(RunRequest))]
    [InlineData("schemas/run-result/abstained.json", typeof(RunResult))]
    [InlineData("schemas/run-result/answered.json", typeof(RunResult))]
    [InlineData("schemas/thread/new-thread.json", typeof(ThreadSummary))]
    public void ContractRoundTripsFixture(string path, Type contractType)
    {
        using var example = LoadExample(path);
        var value = example.RootElement.Deserialize(contractType, ContractJson.Options);
        Assert.NotNull(value);

        var serialized = JsonSerializer.SerializeToElement(value, contractType, ContractJson.Options);

        Assert.True(JsonElement.DeepEquals(example.RootElement, serialized), serialized.GetRawText());
    }

    [Theory]
    [InlineData("invalid/mcp-tools/search_knowledge_base.input/acl-argument.json", typeof(SearchKnowledgeBaseInput))]
    [InlineData("invalid/mcp-tools/search_knowledge_base.input/extra-field.json", typeof(SearchKnowledgeBaseInput))]
    [InlineData("invalid/run-events/completed-without-trace.json", typeof(RunEvent))]
    [InlineData("invalid/run-events/unknown-type.json", typeof(RunEvent))]
    public void DeserializerRejectsMalformedFixture(string path, Type contractType)
    {
        using var example = LoadExample(path);

        Assert.Throws<JsonException>(() => example.RootElement.Deserialize(contractType, ContractJson.Options));
    }

    [Fact]
    public void RetrievalResultMapsToSearchFixture()
    {
        using var example = LoadExample("mcp-tools/search_knowledge_base.output/basic.json");
        var expected = example.RootElement.GetProperty("results")[0];
        var retrieval = new RetrievalResult
        {
            Chunk = new DocumentChunk
            {
                ChunkId = "a1b2c3d4e5f6_chunk_3",
                DocumentId = "a1b2c3d4e5f6",
                FileName = "runbook-database-failover.md",
                DocumentTitle = "Runbook: Database Failover",
                Section = "Promote the replica",
                ChunkIndex = 3,
                Content = "Run `az postgres flexible-server replica promote` against the standby, then update the connection string secret in Key Vault.",
            },
            Score = 0.0331,
            RerankerScore = 3.12,
            Caption = "Promote the standby replica, then rotate the connection string.",
        };

        var hit = retrieval.ToChunkHit("runbook", [retrieval.Chunk.DocumentTitle, retrieval.Chunk.Section]);
        var serialized = JsonSerializer.SerializeToElement(hit, ContractJson.Options);

        Assert.True(JsonElement.DeepEquals(expected, serialized), serialized.GetRawText());
    }

    private static JsonDocument LoadExample(string path)
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "ContractExamples", path));
        return JsonDocument.Parse(stream);
    }
}
