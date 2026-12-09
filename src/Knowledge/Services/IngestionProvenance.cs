using System.ComponentModel;
using System.Diagnostics;
using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Services;

internal static class IngestionProvenance
{
    internal static async Task<IndexedDocumentProvenance> ReadAsync(string path, string contentHash, CancellationToken token)
    {
        var file = new FileInfo(path);
        var sourcePath = file.Directory is { Name: { Length: > 0 } directory } ? $"{directory}/{file.Name}" : file.Name;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        using var git = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = file.DirectoryName!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                ArgumentList = { "log", "-1", "--no-show-signature", "--format=%H%n%an", "--", file.Name }
            }
        };
        try
        {
            if (git.Start())
            {
                var stdout = git.StandardOutput.ReadToEndAsync(limit.Token);
                var stderr = git.StandardError.ReadToEndAsync(limit.Token);
                try
                {
                    await git.WaitForExitAsync(limit.Token);
                    var output = (await stdout).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    await stderr;
                    if (git.ExitCode == 0 && output is [var commit, var author] &&
                        commit.Length is 40 or 64 && commit.All(char.IsAsciiHexDigitLower))
                        return new(sourcePath, contentHash, DateTimeOffset.UtcNow, commit, author);
                }
                catch (OperationCanceledException)
                {
                    try
                    {
                        if (!git.HasExited)
                            git.Kill();
                    }
                    catch (InvalidOperationException) when (git.HasExited)
                    {
                        // The process finished concurrently with cancellation.
                    }
                    token.ThrowIfCancellationRequested();
                }
            }
        }
        catch (Win32Exception)
        {
            // Packaged Knowledge services may not ship the Git executable.
        }

        return new(sourcePath, contentHash, DateTimeOffset.UtcNow, null, null);
    }
}
