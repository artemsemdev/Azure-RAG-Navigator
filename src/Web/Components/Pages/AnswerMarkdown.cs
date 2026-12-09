using System.Globalization;
using System.Text.RegularExpressions;
using RAGNavigator.Contracts;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace RAGNavigator.Web.Components.Pages;

internal static partial class AnswerMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();

    public static string Render(string text, IReadOnlyList<Citation>? citations = null, IReadOnlySet<string>? allowedHosts = null)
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
            link.Url = AllowedAddress(url, allowedHosts)?.AbsoluteUri ?? "#";
            link.GetAttributes().AddProperty("rel", "noopener noreferrer");
        }
        foreach (var autoLink in document.Descendants<AutolinkInline>().ToList())
        {
            if (AllowedAddress(autoLink.Url, allowedHosts) is not { } address)
            {
                autoLink.ReplaceBy(new LiteralInline(autoLink.Url));
                continue;
            }

            var link = new LinkInline(address.AbsoluteUri, string.Empty);
            link.AppendChild(new LiteralInline(autoLink.Url));
            link.GetAttributes().AddProperty("rel", "noopener noreferrer");
            autoLink.ReplaceBy(link);
        }
        if (citations is { Count: > 0 })
            LinkCitations(document, citations);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var renderer = new HtmlRenderer(output);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        return output.ToString();
    }

    private static void LinkCitations(MarkdownDocument document, IReadOnlyList<Citation> citations)
    {
        var byMarker = citations.ToDictionary(citation => citation.Marker);
        foreach (var literal in document.Descendants<LiteralInline>().Where(item => item.Parent is not LinkInline).ToList())
        {
            var text = literal.Content.ToString();
            var cursor = 0;
            var markers = Marker().Matches(text).Select(match =>
                (Match: match, Citation: byMarker.GetValueOrDefault(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))));
            foreach (var (match, citation) in markers.Where(marker => marker.Citation is not null))
            {
                literal.InsertBefore(new LiteralInline(text[cursor..match.Index]));
                var link = new LinkInline($"/Sources/{Uri.EscapeDataString(citation!.SourceId)}?chunk={Uri.EscapeDataString(citation.ChunkId)}", citation.Title ?? citation.FileName);
                link.AppendChild(new LiteralInline(match.Value));
                link.GetAttributes().AddProperty("rel", "noopener noreferrer");
                literal.InsertBefore(link);
                cursor = match.Index + match.Length;
            }
            if (cursor > 0)
                literal.ReplaceBy(new LiteralInline(text[cursor..]));
        }
    }

    [GeneratedRegex(@"\[([1-9][0-9]?)\]")]
    private static partial Regex Marker();

    private static Uri? AllowedAddress(string? url, IReadOnlySet<string>? allowedHosts) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme == "https"
        && address.UserInfo.Length == 0 && allowedHosts?.Contains(address.IdnHost) == true ? address : null;
}
