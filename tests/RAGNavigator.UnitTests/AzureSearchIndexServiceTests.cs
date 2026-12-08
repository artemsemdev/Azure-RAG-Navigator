using System.Globalization;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using RAGNavigator.Infrastructure.Configuration;
using RAGNavigator.Knowledge.Configuration;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Search;
using Xunit;

namespace RAGNavigator.Tests;

public class AzureSearchIndexServiceTests
{
    [Theory]
    [InlineData("scalar", typeof(ScalarQuantizationCompression))]
    [InlineData("binary", typeof(BinaryQuantizationCompression))]
    public async Task IndexUsesConfiguredDimensionsAndCompression(string mode, Type implementation)
    {
        var indexClient = Substitute.For<SearchIndexClient>();
        var service = new AzureSearchIndexService(indexClient, null!, Options.Create(new AzureSearchOptions
        {
            VectorDimensions = 768,
            VectorCompression = mode,
        }), Substitute.For<ILogger<AzureSearchIndexService>>());
        var token = TestContext.Current.CancellationToken;

        await service.CreateOrUpdateIndexAsync(token);

        await indexClient.Received(1).CreateOrUpdateIndexAsync(
            Arg.Is<SearchIndex>(index => HasVectorProfile(index, implementation)), cancellationToken: token);
    }

    private static bool HasVectorProfile(SearchIndex index, Type implementation)
    {
        var vector = index.Fields.Single(field => field.Name == nameof(SearchIndexDocument.ContentVector));
        var compression = index.VectorSearch.Compressions.Single();
        return vector.VectorSearchDimensions == 768 &&
            index.VectorSearch.Profiles.Single().CompressionName == compression.CompressionName &&
            compression.GetType() == implementation &&
            compression.RescoringOptions.EnableRescoring == true &&
            compression.RescoringOptions.DefaultOversampling == 3;
    }

    [Fact]
    public async Task UploadChunksAsync_EmbeddingDimensionMismatch_ThrowsBeforeUpload()
    {
        var service = new AzureSearchIndexService(
            indexClient: null!,
            searchClient: null!,
            options: Options.Create(new AzureSearchOptions
            {
                Endpoint = "https://fake.search.windows.net",
                IndexName = "test-index"
            }),
            logger: Substitute.For<ILogger<AzureSearchIndexService>>());

        var chunk = new DocumentChunk
        {
            ChunkId = "doc_chunk_0",
            DocumentId = "doc",
            DocumentTitle = "Doc",
            FileName = "doc.md",
            Section = "Section",
            ChunkIndex = 0,
            Content = "Content",
            Embedding = new float[] { 0.1f, 0.2f, 0.3f }
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UploadChunksAsync([chunk]));

        Assert.Contains("embedding dimension 3", ex.Message);
        Assert.Contains(SearchIndexDocument.ContentVectorDimensions.ToString(CultureInfo.CurrentCulture), ex.Message);
    }
}
