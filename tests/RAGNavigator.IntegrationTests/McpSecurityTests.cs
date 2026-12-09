using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using NSubstitute;
using RAGNavigator.Contracts;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Service;
using RAGNavigator.Knowledge.Services;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class McpSecurityTests
{
    [Fact]
    public async Task McpRequiresServiceCredentialsAndRejectsAnUntrustedOrExpiredCallerContext()
    {
        var token = TestContext.Current.CancellationToken;
        var sharedToken = Guid.NewGuid().ToString("N");
        using var trusted = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var unrelated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = new string('a', 64);
        var now = DateTimeOffset.UtcNow;

        await using var root = new WebApplicationFactory<KnowledgeServiceMarker>();
        await using var factory = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Security:McpBearerToken", sharedToken);
            builder.UseSetting("Security:CallerContextPublicKey", Convert.ToBase64String(trusted.ExportSubjectPublicKeyInfo()));
            builder.ConfigureServices(services =>
            {
                var reader = Substitute.For<IMcpKnowledgeReader>();
                reader.ListDocumentsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<int>(), "", Arg.Any<CancellationToken>(), callerGroups: Arg.Any<IReadOnlyList<string>>())
                    .Returns(new ListDocumentsOutput([], null));
                services.AddSingleton(reader);
                services.AddSingleton(Substitute.For<ISearchIndexService>());
                services.AddSingleton(Substitute.For<IDocumentChunkReader>());
                services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
                services.AddSingleton<DocumentProcessor>();
            });
        });

        using var http = factory.CreateClient();
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        using var anonymousBody = new StringContent("{}", Encoding.UTF8, "application/json");
        using var anonymous = await http.PostAsync("/mcp", anonymousBody, token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", sharedToken);
        string[] invalid =
        [
            SignedCallerContext.Sign(unrelated, subject, ["Reader"], [], now),
            SignedCallerContext.Sign(trusted, subject, ["Reader"], [], now.AddMinutes(-3)),
        ];
        foreach (var context in invalid)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            request.Headers.Add(SignedCallerContext.HeaderName, context);
            using var denied = await http.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }

        var jobPath = $"/admin/ingestions/{Guid.NewGuid()}";
        foreach (var (role, expected) in new[] { ("Reader", HttpStatusCode.Forbidden), ("Admin", HttpStatusCode.NotFound) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, jobPath);
            request.Headers.Add(SignedCallerContext.HeaderName,
                SignedCallerContext.Sign(trusted, subject, [role], [], now));
            using var status = await http.SendAsync(request, token);
            Assert.Equal(expected, status.StatusCode);
        }

        http.DefaultRequestHeaders.Add(SignedCallerContext.HeaderName,
            SignedCallerContext.Sign(trusted, subject, ["Reader"], [], now));
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: token);
        var result = await client.CallToolAsync("list_documents",
            new Dictionary<string, object?> { ["limit"] = 1 }, cancellationToken: token);
        Assert.False(result.IsError ?? false);
    }

    [Fact]
    public async Task ToolSpanInheritsCallerTraceAndLargeResultsReturnStructuredErrors()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var sharedToken = Guid.NewGuid().ToString("N");
        var traceId = ActivityTraceId.CreateRandom();
        var parent = ActivitySpanId.CreateRandom();
        var observed = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "RAGNavigator.Knowledge.Service",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == "mcp.tool" && activity.TraceId == traceId)
                    observed.TrySetResult(activity);
            },
        };
        ActivitySource.AddActivityListener(listener);

        var reader = Substitute.For<IMcpKnowledgeReader>();
        reader.ListDocumentsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<int>(), "", Arg.Any<CancellationToken>(), callerGroups: Arg.Any<IReadOnlyList<string>>())
            .Returns(info => new ListDocumentsOutput(Enumerable.Range(0, info.Arg<int>()).Select(id =>
                new KnowledgeDocument($"doc-{id}", "guide.md", new string('\u2603', 300), "guide", "current", 1, DateTime.UnixEpoch))
                .ToArray()));

        await using var root = new WebApplicationFactory<KnowledgeServiceMarker>();
        await using var factory = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Security:McpBearerToken", sharedToken);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(reader);
                services.AddSingleton(Substitute.For<ISearchIndexService>());
                services.AddSingleton(Substitute.For<IDocumentChunkReader>());
                services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
                services.AddSingleton<DocumentProcessor>();
            });
        });
        using var http = factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", sharedToken);
        http.DefaultRequestHeaders.Add("traceparent", $"00-{traceId}-{parent}-01");

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: token);
        var result = await client.CallToolAsync("list_documents",
            new Dictionary<string, object?> { ["limit"] = 1 }, cancellationToken: token);
        Assert.False(result.IsError ?? false);
        var activity = await observed.Task.WaitAsync(token);
        Assert.Equal("list_documents", activity.GetTagItem("mcp.tool.name"));
        Assert.Equal("local-mcp", activity.GetTagItem("mcp.caller"));
        Assert.Equal(1, activity.GetTagItem("mcp.result.count"));

        var oversized = await client.CallToolAsync("list_documents",
            new Dictionary<string, object?> { ["limit"] = 100 }, cancellationToken: token);
        Assert.True(oversized.IsError);
        Assert.Equal("output_limit", oversized.StructuredContent?.GetProperty("code").GetString());
    }
}
