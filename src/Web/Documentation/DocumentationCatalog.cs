using System.Globalization;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace RAGNavigator.Web.Documentation;

internal sealed class DocumentationCatalog
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseAutoIdentifiers().UseYamlFrontMatter().DisableHtml().Build();
    private readonly Dictionary<string, string> _files = Directory
        .GetFiles(Path.Join(AppContext.BaseDirectory, "Documentation"), "*.md")
        .ToDictionary(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);

    public string? Render(string name)
    {
        if (!_files.TryGetValue(name, out var file))
            return null;
        var document = Markdown.Parse(File.ReadAllText(file), Pipeline);
        if (document.OfType<HeadingBlock>().FirstOrDefault() is { Level: 1 } heading)
            document.Remove(heading);
        foreach (var link in document.Descendants<LinkInline>().Where(link => link.Url is not null))
            link.Url = Resolve(link.Url!);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var renderer = new Markdig.Renderers.HtmlRenderer(output);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        return output.ToString();
    }

    public static bool HasDiagram(string name) =>
        !string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name &&
        File.Exists(Path.Join(AppContext.BaseDirectory, "Diagrams", $"{name}.html"));

    private string Resolve(string url)
    {
        if (url.StartsWith('#'))
            return url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var target))
            return target.Scheme is "https" or "http" ? target.AbsoluteUri : "#";
        var fragment = url.IndexOf('#', StringComparison.Ordinal);
        var path = fragment < 0 ? url : url[..fragment];
        var suffix = fragment < 0 ? "" : url[fragment..];
        var filename = Path.GetFileName(path);
        if (Path.GetExtension(filename) == ".md" && _files.ContainsKey(Path.GetFileNameWithoutExtension(filename)))
            return $"/Docs/{Uri.EscapeDataString(Path.GetFileNameWithoutExtension(filename))}{suffix}";
        if (path.StartsWith("images/", StringComparison.Ordinal) || path.StartsWith("../diagrams/svg/", StringComparison.Ordinal))
            return $"/diagrams/{Uri.EscapeDataString(filename)}";
        return "#";
    }
}
