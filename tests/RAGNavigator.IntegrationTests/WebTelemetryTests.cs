using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class WebTelemetryTests
{
    [Fact]
    public async Task BffPropagatesTheIncomingTraceToAgent()
    {
        var token = TestContext.Current.CancellationToken;
        var dependency = WebApplication.CreateBuilder();
        dependency.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var agent = dependency.Build();
        agent.MapPost("/v1/threads", (HttpContext context) => Results.Json(new
        {
            traceparent = context.Request.Headers["traceparent"].ToString()
        }, statusCode: 201));
        await agent.StartAsync(token);

        var trace = ActivityTraceId.CreateRandom();
        var spans = new CapturedTrace(trace);
        await using var application = new WebApplicationFactory<Program>();
        await using var host = application.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:Endpoint"] = agent.Urls.Single(),
                ["Agent:BffToken"] = "integration-test-token"
            }));
            builder.ConfigureServices(services => services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddProcessor(spans)));
        });
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var started = host.CreateClient();
        using var client = new HttpClient(new SocketsHttpHandler { ActivityHeadersPropagator = null })
        {
            BaseAddress = started.BaseAddress
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/threads");
        request.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");
        using var response = await client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(trace.ToString(), await response.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
        var server = await spans.Server.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Contains(spans.Activities, span => span.Kind == ActivityKind.Client && span.ParentSpanId == server.SpanId);
    }

    private sealed class CapturedTrace(ActivityTraceId id) : BaseProcessor<Activity>
    {
        internal ConcurrentQueue<Activity> Activities { get; } = new();
        internal TaskCompletionSource<Activity> Server { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void OnEnd(Activity activity)
        {
            if (activity.TraceId != id)
                return;

            Activities.Enqueue(activity);
            if (activity.Kind == ActivityKind.Server && activity.DisplayName == "POST /api/threads")
                Server.TrySetResult(activity);
        }
    }
}
