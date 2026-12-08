using RAGNavigator.Knowledge.Services;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class DocumentMetadataTests
{
    [Theory]
    [InlineData("adr-001-event-driven-architecture.md", "adr")]
    [InlineData("adr-002-aks-multitenancy.md", "adr")]
    [InlineData("onboarding-platform-team.md", "onboarding")]
    [InlineData("postmortem-2024-02-api-outage.md", "postmortem")]
    [InlineData("runbook-database-failover.md", "runbook")]
    [InlineData("standard-api-design-guidelines.md", "standard")]
    [InlineData("standard-observability.md", "standard")]
    public async Task ClassifiesEverySampleDocument(string fileName, string type)
    {
        var path = Path.Join(AppContext.BaseDirectory, "MetadataSamples", fileName);
        var content = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);

        var chunks = new MarkdownDocumentChunker().Chunk(content, fileName, fileName);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, chunk => Assert.Equal(type, chunk.DocType));
    }

    [Fact]
    public void FrontmatterOverridesFilenameAndIsExcludedFromChunks()
    {
        const string input = """
            ---
            title: "Catalog: recovery"
            docType: runbook
            status: superseded
            date: 2026-03-01
            owner: Platform Engineering
            ---
            # Recovery Procedure

            This recovery procedure documents how the platform team restores persisted state, verifies service readiness, and records the recovery outcome after a deployment.
            """;

        var chunk = Assert.Single(new MarkdownDocumentChunker().Chunk(input, "adr-001.md", "Fallback title"));

        Assert.Equal("Catalog: recovery", chunk.DocumentTitle);
        Assert.Equal("runbook", chunk.DocType);
        Assert.Equal("superseded", chunk.Status);
        Assert.Equal(new DateOnly(2026, 3, 1), chunk.DocumentDate);
        Assert.Equal("Platform Engineering", chunk.DocumentOwner);
        Assert.DoesNotContain("owner:", chunk.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadsStatusSuccessorAndReviewDateFromAdrHeader()
    {
        const string input = """
            # ADR-001: Resilience

            **Status:** Superseded
            **Last Reviewed:** 2026-03-01
            > Superseded by [ADR-002](adr-002.md).

            The decision previously described how failover worked before the platform adopted automated recovery and introduced explicit traffic handoff checks.
            """;
        var chunk = Assert.Single(new MarkdownDocumentChunker().Chunk(input, "adr-001.md", "ADR-001: Resilience"));

        Assert.Equal("superseded", chunk.Status);
        Assert.Equal("ADR-001", chunk.DocumentReference);
        Assert.Equal("ADR-002", chunk.SupersededBy);
        Assert.Equal(new DateOnly(2026, 3, 1), chunk.LastReviewed);
    }
}
