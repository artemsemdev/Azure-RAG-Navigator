using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace RAGNavigator.Knowledge.Services;

internal sealed partial record MarkdownMetadata(
    string Body, string Title, string DocType, string Status, DateOnly? Date, string? Owner)
{
    internal static MarkdownMetadata Read(string content, string fileName, string fallbackTitle)
    {
        if (!content.StartsWith("---\n", StringComparison.Ordinal) && !content.StartsWith("---\r\n", StringComparison.Ordinal))
            return Create(content, fileName, fallbackTitle, ReadLegacyFields(content));

        var start = content.IndexOf('\n', StringComparison.Ordinal) + 1;
        var end = FrontmatterEnd().Match(content, start);
        if (!end.Success || end.Index - start > 16384)
            throw new FormatException("Markdown frontmatter is missing its closing delimiter or exceeds 16 KiB.");

        try
        {
            using var input = new StringReader(content[start..end.Index]);
            var yaml = new YamlStream();
            yaml.Load(input);
            var fields = yaml.Documents.Count == 1 && yaml.Documents[0].RootNode is YamlMappingNode mapping
                ? mapping.Children.Where(pair => pair.Key is YamlScalarNode && pair.Value is YamlScalarNode)
                    .ToDictionary(pair => ((YamlScalarNode)pair.Key).Value ?? string.Empty,
                        pair => ((YamlScalarNode)pair.Value).Value, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            return Create(content[(end.Index + end.Length)..], fileName, fallbackTitle, fields);
        }
        catch (YamlException exception)
        {
            throw new FormatException("Markdown frontmatter must be valid YAML.", exception);
        }
    }

    private static MarkdownMetadata Create(
        string body, string fileName, string fallbackTitle, Dictionary<string, string?> fields)
    {
        var title = Value(fields, "title") ?? fallbackTitle;
        var type = (Value(fields, "docType") ?? Value(fields, "doc_type") ?? Value(fields, "type"))?.ToLowerInvariant();
        if (type is not ("adr" or "runbook" or "postmortem" or "standard" or "onboarding" or "architecture" or "guide" or "other"))
        {
            var name = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
            var match = DocumentTypePrefix().Match(name);
            type = match.Success ? match.Groups[1].Value : NumberedArchitectureFile().IsMatch(name) ? "architecture" : "other";
        }

        var status = Value(fields, "status")?.ToLowerInvariant();
        if (status is not ("accepted" or "superseded" or "deprecated" or "draft"))
            status = "current";

        var dateText = Value(fields, "date") ?? Value(fields, "last updated");
        DateOnly? date = DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed) ? parsed : null;

        return new MarkdownMetadata(body, title, type, status, date, Value(fields, "owner"));
    }

    private static Dictionary<string, string?> ReadLegacyFields(string content)
    {
        var fields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(content);
        for (var index = 0; index < 20 && reader.ReadLine() is { } line; index++)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
                break;
            var match = LegacyField().Match(line);
            if (match.Success)
                fields.TryAdd(match.Groups[1].Value, match.Groups[2].Value);
        }

        return fields;
    }

    private static string? Value(Dictionary<string, string?> fields, string key) =>
        fields.GetValueOrDefault(key)?.Trim() is { Length: > 0 } value ? value : null;

    [GeneratedRegex(@"^---[ \t]*\r?(?:\n|$)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FrontmatterEnd();

    [GeneratedRegex(@"^(?:[0-9]+-)?(adr|runbook|postmortem|standard|onboarding|architecture|guide)(?:-|$)", RegexOptions.CultureInvariant)]
    private static partial Regex DocumentTypePrefix();

    [GeneratedRegex(@"^[0-9]+-", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedArchitectureFile();

    [GeneratedRegex(@"^\*\*(status|date|owner|last updated):\*\*\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyField();
}
