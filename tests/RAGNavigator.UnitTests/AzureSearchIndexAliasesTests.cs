using Azure;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using NSubstitute;
using RAGNavigator.Knowledge.Search;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class AzureSearchIndexAliasesTests
{
    [Fact]
    public async Task TargetAliasUsesConditionalUpdateWithVersionedIndexName()
    {
        var client = Substitute.For<SearchIndexClient>();
        var rawResponse = Substitute.For<Response>();
        var alias = new SearchAlias("rag-navigator", "rag-navigator-v1");
        var token = TestContext.Current.CancellationToken;
        client.GetAliasAsync(alias.Name, token).Returns(Response.FromValue(alias, rawResponse));

        await new AzureSearchIndexAliases(client).SwitchAsync(alias.Name, 2, token);

        await client.Received(1).CreateOrUpdateAliasAsync(
            Arg.Is<SearchAlias>(item => item.Name == "rag-navigator" && item.Indexes.Single() == "rag-navigator-v2"),
            onlyIfUnchanged: true, token);
    }
}
