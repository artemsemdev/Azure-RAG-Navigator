extern alias AspireAppHost;

using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Microsoft.Playwright;
using Xunit;

namespace RAGNavigator.E2ETests;

public sealed class BrowserFixture : IAsyncLifetime
{
    private DistributedApplication? _application;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private Uri? _website;

    public async ValueTask InitializeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<AspireAppHost::Program>(
            ["--environment=Development", "--RAGNAV_MODE=offline", "--Features:Inspect=true"],
            (options, _) => options.DisableDashboard = true, token);
        _application = await builder.BuildAsync(token);
        await _application.StartAsync(token);
        await _application.ResourceNotifications.WaitForResourceHealthyAsync("agent", token);
        await _application.ResourceNotifications.WaitForResourceHealthyAsync("web", token);
        using var client = _application.CreateHttpClient("web");
        _website = client.BaseAddress;
        _playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("PLAYWRIGHT_CHROMIUM_EXECUTABLE")
        });
    }

    public async Task RunAsync(string scenario, Func<IPage, Task> test)
    {
        var artifacts = Path.GetFullPath(Environment.GetEnvironmentVariable("E2E_ARTIFACTS") ?? "TestResults/browser");
        Directory.CreateDirectory(artifacts);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = _website!.AbsoluteUri,
            RecordVideoDir = artifacts,
            ViewportSize = new ViewportSize { Width = 1280, Height = 880 }
        });
        context.SetDefaultTimeout(15000);
        await context.Tracing.StartAsync(new TracingStartOptions { Screenshots = true, Snapshots = true });
        var page = await context.NewPageAsync();
        try
        {
            await test(page);
            await context.Tracing.StopAsync();
            await context.CloseAsync();
            if (page.Video is { } video)
                await video.DeleteAsync();
        }
        catch
        {
            await context.Tracing.StopAsync(new TracingStopOptions { Path = Path.Combine(artifacts, $"{scenario}.zip") });
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(artifacts, $"{scenario}.png") });
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
            await _browser.DisposeAsync();
        _playwright?.Dispose();
        if (_application is not null)
            await _application.DisposeAsync();
    }
}
