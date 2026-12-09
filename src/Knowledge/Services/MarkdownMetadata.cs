using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace RAGNavigator.Knowledge.Services;

internal sealed partial record MarkdownMetadata(
    string Body, string Title, string DocType, string Status, DateOnly? Date, string? Owner,
    string? DocumentReference, string? SupersededBy, DateOnly? LastReviewed, IReadOnlyList<string> AclGroups)
{
    internal static MarkdownMetadata Read(string content, string fileName, string fallbackTitle)
    {
        if (!content.StartsWith("---\n", StringComparison.Ordinal) && !content.StartsWith("---\r\n", StringComparison.Ordinal))
            return Create(content, fileName, fallbackTitle, ReadLegacyFields(content), ["@staff"]);

        var start = content.IndexOf('\n', StringComparison.Ordinal) + 1;
        var end = FrontmatterEnd().Match(content, start);
        if (!end.Success || end.Index - start > 16384)
            throw new FormatException("Markdown frontmatter is missing its closing delimiter or exceeds 16 KiB.");

        try
        {
            using var input = new StringReader(content[start..end.Index]);
            var yaml = new YamlStream();
            yaml.Load(input);
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode mapping)
                throw new FormatException("Markdown frontmatter must contain one mapping.");
            var fields = mapping.Children.Where(pair => pair.Key is YamlScalarNode && pair.Value is YamlScalarNode)
                .ToDictionary(pair => ((YamlScalarNode)pair.Key).Value ?? string.Empty,
                    pair => ((YamlScalarNode)pair.Value).Value, StringComparer.OrdinalIgnoreCase);
            var groups = ReadAccessGroups(mapping, fields);
            var body = content[(end.Index + end.Length)..];
            foreach (var (key, value) in ReadLegacyFields(body))
                fields.TryAdd(key, value);
            return Create(body, fileName, fallbackTitle, fields, groups);
        }
        catch (YamlException exception)
        {
            throw new FormatException("Markdown frontmatter must be valid YAML.", exception);
        }
    }

    private static MarkdownMetadata Create(
        string body, string fileName, string fallbackTitle, Dictionary<string, string?> fields, IReadOnlyList<string> groups)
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
        if (status is not ("accepted" or "superseded" or "deprecated" or "draft" or "proposed"))
            status = "current";

        var date = ParseDate(Value(fields, "date") ?? Value(fields, "last updated"));
        var reviewed = ParseDate(Value(fields, "lastReviewed") ?? Value(fields, "last reviewed"));
        var successor = FindAdrReference(Value(fields, "supersededBy") ?? Value(fields, "superseded by"));
        var reference = FindAdrReference(title) ?? FindAdrReference(fileName);
        return new MarkdownMetadata(body, title, type, status, date, Value(fields, "owner"), reference, successor, reviewed, groups);
    }

    private static string[] ReadAccessGroups(YamlMappingNode mapping, Dictionary<string, string?> fields)
    {
        if (!fields.TryGetValue("classification", out var value))
        {
            if (mapping.Children.Keys.OfType<YamlScalarNode>().Any(key =>
                string.Equals(key.Value, "classification", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key.Value, "allowed_groups", StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("Documents with access metadata require a scalar classification.");
            return ["@staff"];
        }

        return value?.Trim().ToLowerInvariant() switch
        {
            "public" => [],
            "internal" => ["@staff"],
            "restricted" => ReadRestrictedGroups(mapping),
            _ => throw new FormatException("Unknown document classification."),
        };
    }

    private static string[] ReadRestrictedGroups(YamlMappingNode mapping)
    {
        if (!mapping.Children.TryGetValue(new YamlScalarNode("allowed_groups"), out var value)
            || value is not YamlSequenceNode { Children.Count: > 0 and <= 32 } groups)
            throw new FormatException("Restricted documents must specify allowed_groups.");
        return groups.Children.Select(group => group is YamlScalarNode { Value: { Length: > 1 and <= 64 } path } && path.StartsWith('/')
            ? path
            : throw new FormatException("Allowed groups must use absolute identity-provider group paths."))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed) ? parsed : null;

    private static string? FindAdrReference(string? value) =>
        value is not null && AdrReference().Match(value) is { Success: true } match
            ? match.Value.ToUpperInvariant()
            : null;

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
            if (SuccessorHeader().Match(line) is { Success: true } successor)
                fields.TryAdd("superseded by", successor.Groups[1].Value);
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

    [GeneratedRegex(@"^\*\*(status|date|owner|last updated|last reviewed|superseded by):\*\*\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyField();

    [GeneratedRegex(@"ADR-[0-9]{1,5}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AdrReference();

    [GeneratedRegex(@"^>\s*\*{0,2}Superseded by\*{0,2}:?\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuccessorHeader();
}
