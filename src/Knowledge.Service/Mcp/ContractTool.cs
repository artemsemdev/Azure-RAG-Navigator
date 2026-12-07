using System.Diagnostics;
using System.Text.Json;
using Json.Schema;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RAGNavigator.Contracts;

namespace RAGNavigator.Knowledge.Service.Mcp;

internal sealed class ContractTool<TInput, TOutput> : McpServerTool
    where TInput : class
    where TOutput : class
{
    private const int ChunkCharacters = 2000;
    private const int ResponseBytes = 64 * 1024;
    private readonly IHttpContextAccessor _context;
    private readonly ILogger _logger;
    private readonly JsonSchema _inputSchema;
    private readonly JsonSchema _outputSchema;
    private readonly Func<TInput, CancellationToken, Task<TOutput?>> _invoke;

    internal ContractTool(IServiceProvider services, string name, Func<TInput, CancellationToken, Task<TOutput?>> invoke)
    {
        _context = services.GetRequiredService<IHttpContextAccessor>();
        _logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("RAGNavigator.Knowledge.Mcp");
        var input = McpContractSchemas.Get(name, "input");
        var output = McpContractSchemas.Get(name, "output");
        ProtocolTool = new Tool
        {
            Name = name,
            Description = input.GetProperty("description").GetString(),
            InputSchema = input,
            OutputSchema = output,
            Annotations = new ToolAnnotations { ReadOnlyHint = true, DestructiveHint = false, OpenWorldHint = false },
        };
        _inputSchema = JsonSchema.FromText(input.GetRawText());
        _outputSchema = JsonSchema.FromText(output.GetRawText());
        _invoke = invoke;
    }

    public override Tool ProtocolTool { get; }

    public override IReadOnlyList<object> Metadata => [];

    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        var caller = _context.HttpContext?.User.Identity?.Name ?? "unknown";
        using var span = McpToolTelemetry.Source.StartActivity("mcp.tool");
        var traceId = Activity.Current?.TraceId.ToString();
        span?.SetTag("mcp.tool.name", ProtocolTool.Name);
        span?.SetTag("mcp.caller", caller);
        var started = Stopwatch.GetTimestamp();
        var outcome = "cancelled";
        var count = 0;
        try
        {
            var arguments = JsonSerializer.SerializeToElement(
                request.Params?.Arguments ?? new Dictionary<string, JsonElement>());
            if (!_inputSchema.Evaluate(arguments).IsValid)
                return Fail("invalid_arguments", "Arguments do not match the tool schema.");

            var input = arguments.Deserialize<TInput>(ContractJson.Options);
            if (input is null)
                return Fail("invalid_arguments", "Arguments do not match the tool schema.");

            var output = await _invoke(input, cancellationToken);
            if (output is null)
                return Fail("not_found", "The requested data or cursor was not found.");

            var (boundedOutput, resultCount) = LimitChunks(output);
            var payload = JsonSerializer.SerializeToElement(boundedOutput, ContractJson.Options);
            var result = new CallToolResult
            {
                StructuredContent = payload,
                Content = [new TextContentBlock { Text = payload.GetRawText() }],
            };
            if (JsonSerializer.SerializeToUtf8Bytes(result).Length > ResponseBytes)
                return Fail("output_limit", "The response exceeded the size limit.");
            if (!_outputSchema.Evaluate(payload).IsValid)
                return Fail("invalid_output", "Knowledge returned data outside the tool schema.");

            outcome = "success";
            count = resultCount;
            return result;
        }
        catch (McpToolInputException)
        {
            return Fail("invalid_arguments", "Query is empty or contains unsupported characters.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
        {
            McpToolTelemetry.CallFailed(_logger, ProtocolTool.Name, error.GetType().Name, traceId);
            return Fail("tool_failed", "The Knowledge tool could not complete.");
        }
        finally
        {
            span?.SetTag("mcp.result.count", count);
            span?.SetTag("mcp.outcome", outcome);
            if (_logger.IsEnabled(LogLevel.Information))
            {
                var durationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                McpToolTelemetry.CallCompleted(_logger, ProtocolTool.Name, durationMs, count, caller, traceId, outcome);
            }
        }

        CallToolResult Fail(string code, string message)
        {
            outcome = code;
            span?.SetStatus(ActivityStatusCode.Error, code);
            var data = JsonSerializer.SerializeToElement(new { code, message });
            return new CallToolResult
            {
                IsError = true,
                StructuredContent = data,
                Content = [new TextContentBlock { Text = data.GetRawText() }],
            };
        }
    }

    private static (object Output, int Count) LimitChunks(TOutput output) => output switch
    {
        SearchKnowledgeBaseOutput search => (search with { Results = search.Results.Select(LimitHit).ToArray() }, search.Results.Count),
        GetChunkOutput chunk => (new GetChunkOutput(LimitHit(chunk.Chunk), chunk.Expanded.Select(LimitHit).ToArray()), 1 + chunk.Expanded.Count),
        ListDocumentsOutput docs => (docs, docs.Documents.Count),
        _ => (output, 0),
    };

    private static ChunkHit LimitHit(ChunkHit hit)
    {
        if (hit.Content.Length <= ChunkCharacters)
            return hit;

        var length = char.IsHighSurrogate(hit.Content[ChunkCharacters - 1]) ? ChunkCharacters - 1 : ChunkCharacters;
        return hit with { Content = hit.Content[..length] };
    }
}
