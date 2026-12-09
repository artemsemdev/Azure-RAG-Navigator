using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace RAGNavigator.E2ETests;

[Trait("Category", "BrowserE2E")]
public sealed class PlaygroundTests(BrowserFixture fixture) : IClassFixture<BrowserFixture>
{
    [Fact]
    public Task ComparesOfflineKeywordAndVectorSearch() => fixture.RunAsync(nameof(ComparesOfflineKeywordAndVectorSearch), async page =>
    {
        await page.GotoAsync("/Playground");
        var compare = page.GetByRole(AriaRole.Button, new() { Name = "Compare" });
        await Expect(compare).ToBeEnabledAsync();
        await page.GetByLabel("Question", new() { Exact = true }).FillAsync("How do we handle database failovers?");
        var vector = page.GetByRole(AriaRole.Group, new() { Name = "Variant 2" });
        await vector.GetByLabel("Strategy").SelectOptionAsync("vector");
        await vector.GetByLabel("Contextual retrieval").SelectOptionAsync("on");
        await compare.ClickAsync();

        var keywordResults = page.GetByRole(AriaRole.Region, new() { Name = "Variant 1 results" });
        var vectorResults = page.GetByRole(AriaRole.Region, new() { Name = "Variant 2 results" });
        await Expect(keywordResults).ToContainTextAsync("keyword");
        await Expect(vectorResults).ToContainTextAsync("vector");
        await Expect(keywordResults).ToContainTextAsync("nDCG");
        await Expect(vectorResults).ToContainTextAsync("Context selection from these results");
        await keywordResults.Locator("summary").First.ClickAsync();
        await Expect(keywordResults.Locator("mark").First).ToBeVisibleAsync();
        await keywordResults.Locator("summary").First.ClickAsync();
        var accessibility = await page.RunAxe();
        Assert.Empty(accessibility.Violations);
    });
}
