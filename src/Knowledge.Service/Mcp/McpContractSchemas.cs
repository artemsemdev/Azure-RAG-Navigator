using System.Text.Json;
using System.Text.Json.Nodes;

namespace RAGNavigator.Knowledge.Service.Mcp;

internal static class McpContractSchemas
{
    internal static JsonElement Get(string toolName, string direction) =>
        JsonSerializer.SerializeToElement(Expand(Read($"{toolName}.{direction}.schema.json")));

    private static JsonNode Read(string name)
    {
        using var resource = typeof(McpContractSchemas).Assembly.GetManifestResourceStream($"McpContracts.{name}")
            ?? throw new InvalidOperationException($"Missing MCP contract schema '{name}'.");
        return JsonNode.Parse(resource) ?? throw new InvalidOperationException($"Empty MCP contract schema '{name}'.");
    }

    private static JsonNode? Expand(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj["$ref"]?.GetValue<string>() is { } reference)
            {
                var name = reference switch
                {
                    "../schemas/chunk-hit.schema.json" => "chunk-hit.schema.json",
                    "../schemas/doc-type.schema.json" or "doc-type.schema.json" => "doc-type.schema.json",
                    _ => throw new InvalidOperationException($"Unsupported MCP contract reference '{reference}'."),
                };
                return Expand(Read(name));
            }

            return new JsonObject(obj.Select(property => KeyValuePair.Create(property.Key, Expand(property.Value))));
        }

        return node is JsonArray array ? new JsonArray(array.Select(Expand).ToArray()) : node?.DeepClone();
    }
}
