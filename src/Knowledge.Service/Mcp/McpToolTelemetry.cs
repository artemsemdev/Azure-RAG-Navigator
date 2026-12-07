using System.Diagnostics;

namespace RAGNavigator.Knowledge.Service.Mcp;

internal static partial class McpToolTelemetry
{
    internal static readonly ActivitySource Source = new("RAGNavigator.Knowledge.Service");

    [LoggerMessage(Level = LogLevel.Information,
        Message = "MCP tool {Tool} completed in {DurationMs} ms with {ResultCount} results. Caller={Caller} TraceId={TraceId} Outcome={Outcome}")]
    internal static partial void CallCompleted(ILogger logger, string tool, double durationMs, int resultCount,
        string caller, string? traceId, string outcome);

    [LoggerMessage(Level = LogLevel.Error, Message = "MCP tool {Tool} failed. ExceptionType={ExceptionType} TraceId={TraceId}")]
    internal static partial void CallFailed(ILogger logger, string tool, string exceptionType, string? traceId);
}
