using System.Globalization;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace RAGNavigator.Web.Components.Pages;

internal static class AnswerMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();

    public static string Render(string text)
    {
        var document = Markdown.Parse(text, Pipeline);
        foreach (var link in document.Descendants<LinkInline>().ToList())
        {
            if (link.IsImage)
            {
                // Generated answers cannot load external images in the reader's browser.
                link.ReplaceBy(new LiteralInline("[image omitted]"));
                continue;
            }
            var url = link.GetDynamicUrl?.Invoke() ?? link.Url;
            link.GetDynamicUrl = null;
            link.Url = HttpAddress(url)?.AbsoluteUri ?? "#";
        }
        foreach (var link in document.Descendants<AutolinkInline>().ToList())
            if (HttpAddress(link.Url) is null)
                link.ReplaceBy(new LiteralInline(link.Url));
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var renderer = new HtmlRenderer(output);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        return output.ToString();
    }

    private static Uri? HttpAddress(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "https" or "http" ? address : null;
}
