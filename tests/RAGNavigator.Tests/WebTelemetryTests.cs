using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RAGNavigator.Application.Interfaces;
using Xunit;

namespace RAGNavigator.Tests;

public class WebTelemetryTests
{
    [Fact]
    public async Task Chat_ExportsRagSpanMetricAndHttpDependency()
    {
        var spans = new List<Activity>();
        var metrics = new List<MetricSnapshot>();
        await using var mockHost = new WebSecurityTests.TestWebFactory();
        await using var host = mockHost.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddInMemoryExporter(spans))
                .WithMetrics(meter => meter.AddInMemoryExporter(metrics))));
        host.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = host.CreateClient();
        using var dependency = new HttpClient { BaseAddress = client.BaseAddress };

        ActivitySpanId querySpanId = default;
        var chat = host.Services.GetRequiredService<IChatCompletionService>();
        chat.GenerateAnswerAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                querySpanId = Activity.Current!.SpanId;
                using var response = await dependency.GetAsync("/", call.Arg<CancellationToken>());
                response.EnsureSuccessStatusCode();
                return "The SLA is 99.9% [S1].";
            });

        using var result = await client.PostAsJsonAsync("/api/chat", new { question = "What is the SLA?" });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush());
        Assert.True(host.Services.GetRequiredService<MeterProvider>().ForceFlush());

        var rag = Assert.Single(spans, span => span.DisplayName == "rag.query"
            && span.SpanId == querySpanId);
        Assert.Contains(spans, span => span.Kind == ActivityKind.Server
            && span.SpanId == rag.ParentSpanId);
        Assert.Contains(spans, span => span.Kind == ActivityKind.Client
            && span.ParentSpanId == rag.SpanId && span.TraceId == rag.TraceId);
        Assert.Contains(metrics, metric => metric.Name == "ragnavigator.query.count");
    }
}
