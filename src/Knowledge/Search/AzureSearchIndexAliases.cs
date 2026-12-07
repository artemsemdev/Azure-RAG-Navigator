using System.Globalization;
using Azure;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;

namespace RAGNavigator.Knowledge.Search;

public sealed class AzureSearchIndexAliases(SearchIndexClient client)
{
    public async Task SwitchAsync(string aliasName, int version, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(aliasName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        var target = "rag-navigator-v" + version.ToString(CultureInfo.InvariantCulture);
        SearchAlias alias;
        try
        {
            alias = (await client.GetAliasAsync(aliasName, cancellationToken)).Value;
        }
        catch (RequestFailedException error) when (error.Status == 404)
        {
            await client.CreateAliasAsync(new SearchAlias(aliasName, target), cancellationToken);
            return;
        }

        alias.Indexes.Clear();
        alias.Indexes.Add(target);
        await client.CreateOrUpdateAliasAsync(alias, onlyIfUnchanged: true, cancellationToken);
    }
}
