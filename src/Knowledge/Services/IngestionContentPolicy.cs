using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Services;

internal sealed partial class IngestionContentPolicy
{
    internal const string Version = "ingestion-policy-v1";
    private const int MaxBytes = 2 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static async Task<IngestionContent> ReadAsync(string path, ILogger? logger, CancellationToken token)
    {
        if (IsLinked(new FileInfo(path)))
            return Reject(path, "linked_source", logger);

        if (new FileInfo(path).Directory is { } directory && IsLinked(directory))
            return Reject(path, "linked_directory", logger);

        await using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes)
            return Reject(path, "source_too_large", logger);

        var bytes = new byte[Math.Min(MaxBytes + 1, (int)stream.Length + 1)];
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, token);
        if (length == bytes.Length)
            return Reject(path, "source_changed", logger);

        var hash = Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, length))).ToLowerInvariant();
        string original;
        try
        {
            original = StrictUtf8.GetString(bytes, 0, length).TrimStart('\ufeff');
        }
        catch (DecoderFallbackException)
        {
            return Reject(path, "invalid_utf8", logger, hash);
        }

        string visible;
        try
        {
            visible = HiddenMarkup().Replace(original, match => match.Value.Contains('\n') ? "\n" : string.Empty);
        }
        catch (RegexMatchTimeoutException)
        {
            return Reject(path, "markup_limit", logger, hash);
        }
        var clean = new StringBuilder(visible.Length);
        foreach (var rune in visible.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format ||
                category is UnicodeCategory.Control && rune.Value is not ('\n' or '\r' or '\t') ||
                rune.Value is 0x034F or 0x115F or 0x1160 or 0x2800 or 0x3164 or 0xFFA0 or
                    (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF))
                continue;
            clean.Append(rune);
        }

        var sanitized = clean.ToString();
        if (sanitized != original)
            Record("hidden_content_removed", "sanitized", path, hash, logger);

        var redacted = ContactAddress().Replace(sanitized, "[redacted]");
        if (redacted != sanitized)
            Record("pii_redacted", "contact_address", path, hash, logger);
        return new(redacted, hash);
    }

    internal static bool RejectSuspiciousChunks(
        IReadOnlyList<DocumentChunk> chunks, IPromptAttackDetector? detector, string source, string? hash, ILogger? logger)
    {
        if (detector is null || !chunks.Any(chunk => detector.IsSuspicious(chunk.Content)))
            return false;

        Record("document_attack_detected", "heuristic_verdict", source, hash, logger);
        Record("doc_quarantined", "heuristic_verdict", source, hash, logger);
        return true;
    }

    private static bool IsLinked(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    private static IngestionContent Reject(string path, string reason, ILogger? logger, string? hash = null)
    {
        Record("doc_quarantined", reason, path, hash, logger);
        return new(null, hash, reason);
    }

    private static void Record(string securityEvent, string reason, string path, string? hash, ILogger? logger)
    {
        Activity.Current?.AddEvent(new ActivityEvent(securityEvent, tags: new ActivityTagsCollection
        {
            ["security.event"] = securityEvent,
            ["security.reason"] = reason,
            ["document.hash"] = hash
        }));
        if (logger is not null)
            LogEvent(logger, securityEvent, reason, Path.GetFileName(path), hash);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{SecurityEvent}: {Reason} for {Source} with hash {ContentHash}")]
    private static partial void LogEvent(ILogger logger, string securityEvent, string reason, string source, string? contentHash);

    [GeneratedRegex(@"<!--[\s\S]*?(?:-->|\z)|<(script|style|template|iframe|object)(?:\s[^<>]*)?>[\s\S]*?(?:</\1\s*>|\z)|</?[a-z][a-z0-9:-]*(?:\s[^<>]*?)?\s*/?>", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex HiddenMarkup();

    [GeneratedRegex(@"[\w.+-]+@[\w.-]+\.[a-z]{2,}", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex ContactAddress();
}

internal sealed record IngestionContent(string? Text, string? SourceHash, string? RejectionReason = null);
