using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

        var spans = new List<Activity>();
        await using var application = new WebApplicationFactory<Program>();
        await using var host = application.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:Endpoint"] = agent.Urls.Single(),
                ["Agent:BffToken"] = "integration-test-token"
            }));
            builder.ConfigureServices(services => services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddInMemoryExporter(spans)));
        });
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var started = host.CreateClient();
        using var client = new HttpClient(new SocketsHttpHandler { ActivityHeadersPropagator = null })
        {
            BaseAddress = started.BaseAddress
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/threads");
        var trace = ActivityTraceId.CreateRandom();
        request.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");
        using var response = await client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(trace.ToString(), await response.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush());
        var server = Assert.Single(spans, span => span.Kind == ActivityKind.Server && span.TraceId == trace && span.DisplayName == "POST /api/threads");
        Assert.Contains(spans, span => span.Kind == ActivityKind.Client && span.TraceId == trace && span.ParentSpanId == server.SpanId);
    }
}
