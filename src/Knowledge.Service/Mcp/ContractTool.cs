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
    private readonly JsonSchema _inputSchema;
    private readonly JsonSchema _outputSchema;
    private readonly Func<TInput, CancellationToken, Task<TOutput?>> _invoke;

    internal ContractTool(string name, Func<TInput, CancellationToken, Task<TOutput?>> invoke)
    {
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
        var arguments = JsonSerializer.SerializeToElement(
            request.Params?.Arguments ?? new Dictionary<string, JsonElement>());
        if (!_inputSchema.Evaluate(arguments).IsValid)
            return Error("Arguments do not match the tool schema.");

        TInput? input;
        try
        {
            input = arguments.Deserialize<TInput>(ContractJson.Options);
        }
        catch (JsonException)
        {
            return Error("Arguments do not match the tool schema.");
        }

        if (input is null)
            return Error("Arguments do not match the tool schema.");

        var output = await _invoke(input, cancellationToken);
        if (output is null)
            return Error("The requested data or cursor was not found.");

        var payload = JsonSerializer.SerializeToElement(output, ContractJson.Options);
        if (!_outputSchema.Evaluate(payload).IsValid)
            return Error("Knowledge returned data outside the tool schema.");

        return new CallToolResult
        {
            StructuredContent = payload,
            Content = [new TextContentBlock { Text = payload.GetRawText() }],
        };
    }

    private static CallToolResult Error(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }],
    };
}
