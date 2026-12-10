using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class WebSecurityTests
{
    private const string StreamPath = "/api/threads/11111111-1111-4111-8111-111111111111/messages/stream";

    [Theory]
    [InlineData("/")]
    [InlineData("/api/threads")]
    public async Task ResponseIncludesSecurityHeaders(string path)
    {
        await using var app = new TestWebFactory();
        using var client = app.CreateClient();
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("strict-origin-when-cross-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.True(response.Headers.Contains("Permissions-Policy"));
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Contains("img-src 'self' data:", policy);
        Assert.Contains("object-src 'none'", policy);
        Assert.Contains("base-uri 'self'", policy);
        Assert.Contains("form-action 'self'", policy);
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("multipart/form-data")]
    public async Task StreamingRequiresJson(string mediaType)
    {
        await using var app = new TestWebFactory();
        using var client = app.CreateClient();
        using var body = new StringContent("question=hello", Encoding.UTF8, mediaType);
        using var response = await client.PostAsync(StreamPath, body);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task StreamingRejectsEmptyQuestions(string question)
    {
        await using var app = new TestWebFactory();
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync(StreamPath, new { question });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(2000, HttpStatusCode.OK)]
    [InlineData(2001, HttpStatusCode.BadRequest)]
    public async Task StreamingEnforcesQuestionLength(int length, HttpStatusCode status)
    {
        await using var app = new TestWebFactory();
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync(StreamPath, new { question = new string('a', length) });
        Assert.Equal(status, response.StatusCode);
    }

    [Fact]
    public async Task CrossSiteSubmissionIsRejectedBeforeForwarding()
    {
        await using var app = new TestWebFactory();
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, StreamPath)
        {
            Content = JsonContent.Create(new { question = "Hello" })
        };
        request.Headers.Add("Origin", "https://example.invalid");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task BearerModeRejectsAnonymousCallers()
    {
        await using var app = new TestWebFactory(configure: builder => builder
            .UseSetting("Security:AuthMode", "Bearer")
            .UseSetting("Security:Jwt:Authority", "https://login.example.invalid")
            .UseSetting("Security:Jwt:Audience", "navigator-test"));
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync(StreamPath, new { question = "Hello" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task EntraModeChallengesAnonymousCallersWithoutContactingAnIdentityProvider()
    {
        await using var app = new TestWebFactory(configure: builder => builder
            .UseSetting("Security:AuthMode", "Entra")
            .UseSetting("AzureAd:Instance", "https://login.microsoftonline.com/")
            .UseSetting("AzureAd:TenantId", "7fee832a-5efe-4d61-803e-d1d08fd1386b")
            .UseSetting("AzureAd:ClientId", "2254dab3-4ee9-4397-be85-f587c43a8848"));
        using var client = app.CreateClient();
        using var response = await client.GetAsync("/api/threads");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, false)]
    public async Task DebugSwitchIsGatedByEnvironment(string environment, bool enabled, bool expected)
    {
        bool? forwarded = null;
        await using var app = new TestWebFactory(
            send: async (request, token) =>
            {
                using var body = await request.Content!.ReadFromJsonAsync<JsonDocument>(token);
                forwarded = body!.RootElement.GetProperty("debug").GetBoolean();
                return AgentStub.EventStream();
            },
            configure: builder =>
            {
                builder.UseEnvironment(environment);
                builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Security:DebugModeEnabled"] = enabled.ToString()
                }));
            });
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync(StreamPath, new { question = "Hello", debug = true });
        response.EnsureSuccessStatusCode();
        Assert.Equal(expected, forwarded);
    }

    [Fact]
    public async Task StreamingRateLimitRejectsTheTwentyFirstRequest()
    {
        await using var app = new TestWebFactory();
        using var client = app.CreateClient();
        for (var index = 0; index < 20; index++)
        {
            using var accepted = await client.PostAsJsonAsync(StreamPath, new { question = "Hello" });
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }
        using var rejected = await client.PostAsJsonAsync(StreamPath, new { question = "Hello" });
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
    }

    [Fact]
    public async Task StreamConcurrencyLimitReleasesLeasesWhenRequestsFinish()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var forwarded = 0;
        var token = TestContext.Current.CancellationToken;
        await using var app = new TestWebFactory(send: async (_, cancellation) =>
        {
            if (Interlocked.Increment(ref forwarded) == 2)
                entered.TrySetResult();
            await release.Task.WaitAsync(cancellation);
            return AgentStub.EventStream();
        });
        using var client = app.CreateClient();
        var body = new { question = "Hello" };
        var first = client.PostAsJsonAsync(StreamPath, body, token);
        var second = client.PostAsJsonAsync(StreamPath, body, token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            using var rejected = await client.PostAsJsonAsync(StreamPath, body, token);
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.NotNull(rejected.Headers.RetryAfter);
        }
        finally
        {
            release.TrySetResult();
        }
        using var firstResponse = await first;
        using var secondResponse = await second;
        firstResponse.EnsureSuccessStatusCode();
        secondResponse.EnsureSuccessStatusCode();
        using var recovered = await client.PostAsJsonAsync(StreamPath, body, token);
        recovered.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task IncidentSwitchStopsNewChatRunsBeforeForwarding()
    {
        await using var app = new TestWebFactory(
            send: (_, _) => throw new InvalidOperationException("The switch should block forwarding."),
            configure: builder => builder.UseSetting("Security:ChatEnabled", "false"));
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync(StreamPath, new { question = "Hello" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("temporarily read-only", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AgentAdmissionBackpressureKeepsThreadReadsAvailable()
    {
        var forwarded = 0;
        await using var app = new TestWebFactory(send: (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(AgentStub.Threads());

            forwarded++;
            return Task.FromResult(AgentStub.Backpressure());
        });
        using var client = app.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var path = $"/api/runs/{Guid.NewGuid()}/cancel";
        const int rejected = 110;
        for (var index = 0; index < rejected; index++)
        {
            using var busy = await client.PostAsync(path, null, token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(1), busy.Headers.RetryAfter?.Delta);
        }

        using var threads = await client.GetAsync("/api/threads", token);
        threads.EnsureSuccessStatusCode();
        Assert.Equal(rejected, forwarded);
    }

    [Fact]
    public async Task UpstreamFailuresDoNotExposeExceptionDetails()
    {
        await using var app = new TestWebFactory(send: (_, _) => throw new HttpRequestException("private upstream diagnostic"));
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync(StreamPath, new { question = "Hello" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("private upstream diagnostic", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private sealed class TestWebFactory : WebApplicationFactory<Program>
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _send;
        private readonly Action<IWebHostBuilder>? _configure;

        public TestWebFactory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null,
            Action<IWebHostBuilder>? configure = null)
        {
            _send = send;
            _configure = configure;
            UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:BffToken"] = "integration-test-token",
                ["Runtime:Profile"] = "local",
                ["RAGNAV_MODE"] = "offline"
            }));
            builder.ConfigureServices(services => services.AddHttpClient("AgentClient")
                .ConfigurePrimaryHttpMessageHandler(() => new AgentStub(_send ?? ((request, _) => Task.FromResult(
                    request.Method == HttpMethod.Get
                        ? AgentStub.Threads()
                        : AgentStub.EventStream())))));
            _configure?.Invoke(builder);
        }
    }

    private sealed class AgentStub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);

        internal static HttpResponseMessage Threads() => new() { Content = JsonContent.Create(Array.Empty<object>()) };

        internal static HttpResponseMessage Backpressure() => new(HttpStatusCode.ServiceUnavailable)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1)) }
        };

        internal static HttpResponseMessage EventStream() => new()
        {
            Content = new StringContent("event: token\ndata: {\"delta\":\"hello\"}\n\n", Encoding.UTF8, "text/event-stream")
        };
    }
}
