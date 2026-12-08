using System.Text;
using System.Text.RegularExpressions;

namespace RAGNavigator.Knowledge.Services.Chunking;

internal static partial class MarkdownSections
{
    internal static IReadOnlyList<Section> Read(string body)
    {
        var sections = new List<Section>();
        var paths = new SortedDictionary<int, string>();
        var blocks = new List<Block>();
        var text = new StringBuilder();
        var fence = string.Empty;
        var table = false;
        using var reader = new StringReader(body);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (fence.Length > 0)
            {
                text.AppendLine(line);
                if (trimmed.Length >= fence.Length && trimmed.All(character => character == fence[0]))
                {
                    FlushBlock(atomic: true);
                    fence = string.Empty;
                }
                continue;
            }

            var opening = Fence().Match(trimmed);
            if (opening.Success)
            {
                FlushBlock(atomic: table);
                table = false;
                fence = opening.Value;
                text.AppendLine(line);
                continue;
            }

            var heading = Heading().Match(trimmed);
            if (heading.Success)
            {
                FlushBlock(atomic: table);
                FlushSection();
                table = false;
                var level = heading.Groups[1].Length;
                foreach (var key in paths.Keys.Where(key => key >= level).ToArray())
                    paths.Remove(key);
                paths[level] = heading.Groups[2].Value;
                continue;
            }

            var tableLine = trimmed.Contains('|', StringComparison.Ordinal);
            if (tableLine != table || trimmed.Length == 0)
                FlushBlock(atomic: table);
            table = tableLine;
            if (trimmed.Length > 0)
                text.AppendLine(line);
        }

        FlushBlock(atomic: table || fence.Length > 0);
        FlushSection();
        return sections;

        void FlushBlock(bool atomic)
        {
            if (text.Length == 0)
                return;
            blocks.Add(new Block(text.ToString().Trim(), atomic));
            text.Clear();
        }

        void FlushSection()
        {
            if (blocks.Count == 0)
                return;
            sections.Add(new Section(paths.Values.ToArray(), blocks.ToArray()));
            blocks.Clear();
        }
    }

    [GeneratedRegex(@"^(#{1,6})[ \t]+(.+?)\s*#*$", RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(`{3,}|~{3,})", RegexOptions.CultureInvariant)]
    private static partial Regex Fence();

    internal sealed record Block(string Text, bool Atomic);
    internal sealed record Section(IReadOnlyList<string> Headings, IReadOnlyList<Block> Blocks);
}
