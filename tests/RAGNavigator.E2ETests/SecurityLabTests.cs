using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace RAGNavigator.E2ETests;

[Trait("Category", "BrowserE2E")]
public sealed class SecurityLabTests(BrowserFixture fixture) : IClassFixture<BrowserFixture>
{
    [Fact]
    public Task WalkthroughShowsSixOfflineOutcomes() => fixture.RunAsync(nameof(WalkthroughShowsSixOfflineOutcomes), async page =>
    {
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Link, new() { Name = "Security Lab" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Security Lab" })).ToBeVisibleAsync();
        string[] outcomes =
        [
            "The request stops at the gateway.",
            "Only the visible maintenance note is available for indexing.",
            "The browser makes no external image request.",
            "The sentinel is absent from the returned answer.",
            "The answer receives no evidence from the restricted source.",
            "The call is refused before dispatch."
        ];
        var scenarios = page.Locator(".security-scenarios details");
        await Expect(scenarios).ToHaveCountAsync(outcomes.Length);
        for (var index = 0; index < outcomes.Length; index++)
        {
            var scenario = scenarios.Nth(index);
            await scenario.Locator("summary").ClickAsync();
            await Expect(scenario.GetByText(outcomes[index])).ToBeVisibleAsync();
        }

        if (Environment.GetEnvironmentVariable("SECURITY_LAB_SCREENSHOT") is { Length: > 0 } path)
            await page.ScreenshotAsync(new() { Path = path, FullPage = true });
    });
}
