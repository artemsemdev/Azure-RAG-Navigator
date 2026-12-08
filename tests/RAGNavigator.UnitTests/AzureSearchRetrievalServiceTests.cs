using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Search;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class AzureSearchRetrievalServiceTests
{
    [Fact]
    public async Task TargetAdapterAppliesTrustedFiltersAndMapsSearchResults()
    {
        var client = Substitute.For<SearchClient>();
        var rawResponse = Substitute.For<Response>();
        var hit = SearchModelFactory.SearchResult(new SearchIndexDocument
        {
            ChunkId = "doc_chunk_0",
            DocumentId = "doc",
            DocType = "runbook",
            Status = "current",
        }, score: 0.02, highlights: null);
        var results = SearchModelFactory.SearchResults([hit], 1, null, null, rawResponse);
        var cancellationToken = TestContext.Current.CancellationToken;
        client.SearchAsync<SearchIndexDocument>("database", Arg.Any<SearchOptions>(), cancellationToken)
            .Returns(Response.FromValue(results, rawResponse));
        var target = new AzureSearchRetrievalService(client, NullLogger<AzureSearchRetrievalService>.Instance);

        var page = await target.RetrieveAsync(new RetrievalQuery("database", new float[1536])
        {
            CallerGroups = ["eng'ops"],
            DocTypes = ["runbook"],
            SourceIds = ["doc"],
        }, cancellationToken);

        var chunk = Assert.Single(page.Results).Chunk;
        Assert.Equal("runbook", chunk.DocType);
        Assert.Equal("doc", chunk.DocumentId);
        await client.Received(1).SearchAsync<SearchIndexDocument>("database", Arg.Is<SearchOptions>(options =>
            options.Filter == "(not AclGroups/any() or AclGroups/any(g: g eq 'eng''ops')) and (DocType eq 'runbook') and (DocumentId eq 'doc') and Status ne 'superseded'" &&
            options.Size == 50 && options.ScoringProfile == "document-lifecycle" &&
            ((VectorizedQuery)options.VectorSearch.Queries.Single()).KNearestNeighborsCount == 50), cancellationToken);
    }
}
