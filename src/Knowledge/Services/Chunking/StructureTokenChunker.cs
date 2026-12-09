using System.Globalization;
using System.Text;
using Microsoft.ML.Tokenizers;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Services.Chunking;

public sealed class StructureTokenChunker : IDocumentChunker
{
    public const string Strategy = "v2-structure-tokens";
    private readonly Tokenizer _tokenizer;
    private readonly int _target;
    private readonly int _overlap;

    public StructureTokenChunker(Tokenizer tokenizer, int target = 400, int overlap = 50)
    {
        ArgumentNullException.ThrowIfNull(tokenizer);
        if (target is < 64 or > 2048)
            throw new ArgumentOutOfRangeException(nameof(target));
        if (overlap < 0 || overlap >= target / 2)
            throw new ArgumentOutOfRangeException(nameof(overlap));
        _tokenizer = tokenizer;
        _target = target;
        _overlap = overlap;
    }

    public string CacheIdentity => string.Create(CultureInfo.InvariantCulture, $"{Strategy}:{_target}:{_overlap}");

    public IReadOnlyList<DocumentChunk> Chunk(string content, string fileName, string documentTitle)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];

        var metadata = MarkdownMetadata.Read(content, fileName, documentTitle);
        var sourceId = MarkdownDocumentChunker.GenerateDocumentId(fileName);
        var result = new List<DocumentChunk>();
        var sections = MarkdownSections.Read(metadata.Body.Normalize(NormalizationForm.FormC));
        for (var sectionIndex = 0; sectionIndex < sections.Count; sectionIndex++)
        {
            var section = sections[sectionIndex];
            var sectionPath = new[] { metadata.Title }.Concat(section.Headings
                .Where(heading => !string.Equals(heading, metadata.Title, StringComparison.Ordinal))).Take(8).ToArray();
            var header = string.Join(" › ", sectionPath);
            var parentId = string.Create(CultureInfo.InvariantCulture, $"{sourceId}_section_{sectionIndex}");
            var parentText = string.Join("\n\n", section.Blocks.Select(block => block.Text));

            foreach (var text in Split(section.Blocks, header))
            {
                var index = result.Count;
                var id = string.Create(CultureInfo.InvariantCulture, $"{sourceId}_chunk_{index}");
                var previous = result.LastOrDefault();
                if (previous is not null)
                    previous.NextChunkId = id;
                result.Add(new DocumentChunk
                {
                    ChunkId = id,
                    DocumentId = sourceId,
                    DocumentTitle = metadata.Title,
                    FileName = fileName,
                    Section = sectionPath[^1],
                    SectionPath = sectionPath,
                    ChunkIndex = index,
                    Content = text,
                    IndexedText = $"{header}\n\n{text}",
                    ParentId = parentId,
                    ParentText = parentText,
                    PreviousChunkId = previous?.ChunkId,
                    ChunkingStrategy = Strategy,
                    DocType = metadata.DocType,
                    Status = metadata.Status,
                    DocumentDate = metadata.Date,
                    DocumentOwner = metadata.Owner,
                    DocumentReference = metadata.DocumentReference,
                    SupersededBy = metadata.SupersededBy,
                    AclGroups = metadata.AclGroups,
                    LastReviewed = metadata.LastReviewed,
                });
            }
        }

        return result;
    }

    private IEnumerable<string> Split(IReadOnlyList<MarkdownSections.Block> blocks, string header)
    {
        var budget = Math.Max(1, _target - _tokenizer.CountTokens(header + "\n\n"));
        var accumulated = string.Empty;
        var trailingProse = string.Empty;
        foreach (var block in blocks)
        {
            if (block.Atomic && _tokenizer.CountTokens(block.Text) > budget)
            {
                if (accumulated.Length > 0)
                    yield return accumulated;
                yield return block.Text;
                accumulated = trailingProse = string.Empty;
                continue;
            }

            foreach (var text in SplitBlock(block, budget))
            {
                var combined = Join(accumulated, text);
                if (accumulated.Length > 0 && _tokenizer.CountTokens(combined) > budget)
                {
                    yield return accumulated;
                    var overlap = Suffix(trailingProse, Math.Min(_overlap, budget / 3));
                    combined = Join(overlap, text);
                    if (_tokenizer.CountTokens(combined) > budget)
                        combined = text;
                }

                accumulated = combined;
                trailingProse = block.Atomic ? string.Empty : text;
            }
        }

        if (accumulated.Length > 0)
            yield return accumulated;
    }

    private IEnumerable<string> SplitBlock(MarkdownSections.Block block, int budget)
    {
        var input = block.Text;
        if (block.Atomic)
        {
            yield return input;
            yield break;
        }

        while (input.Length > 0)
        {
            var end = _tokenizer.GetIndexByTokenCount(input, budget, out _, out _);
            if (end == 0)
                end = char.IsSurrogatePair(input, 0) ? 2 : 1;
            var text = input[..end];
            yield return text;
            if (end == input.Length)
                yield break;

            var overlap = Suffix(text, Math.Min(_overlap, budget / 3));
            var advance = Math.Max(1, end - overlap.Length);
            if (char.IsLowSurrogate(input[advance]))
                advance++;
            input = input[advance..];
        }
    }

    private string Suffix(string text, int limit) =>
        limit == 0 || text.Length == 0 ? string.Empty :
            text[_tokenizer.GetIndexByTokenCountFromEnd(text, limit, out _, out _)..];

    private static string Join(string first, string second) =>
        first.Length == 0 ? second : $"{first}\n\n{second}";
}
