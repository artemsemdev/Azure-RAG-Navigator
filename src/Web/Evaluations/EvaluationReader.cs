using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;

namespace RAGNavigator.Web.Evaluations;

internal sealed class EvaluationReader(IHttpClientFactory clients, IConfiguration settings, HybridCache cache, IMemoryCache fallback)
{
    private static readonly string[] Metrics = ["correctness", "groundedness", "answer_relevance", "context_relevance", "citation_precision", "refusal_accuracy"];
    private static readonly HybridCacheEntryOptions CacheOptions = new() { Expiration = TimeSpan.FromMinutes(2) };

    public static void Register(IServiceCollection services)
    {
        services.AddHybridCache();
        services.AddMemoryCache();
        services.AddSingleton<EvaluationReader>();
        services.AddHttpClient("langfuse-evaluations", client => client.Timeout = TimeSpan.FromSeconds(4))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    public async ValueTask<EvaluationSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var dataset = settings["Langfuse:DatasetName"] ?? "rag-navigator-golden-v2";
        if (!settings.GetValue("Features:LlmOps", false))
            return new EvaluationSnapshot(dataset, "disabled", []);
        if (!Uri.TryCreate(settings["Langfuse:ApiUrl"], UriKind.Absolute, out var host) || !host.IsLoopback ||
            host.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(host.UserInfo) ||
            settings["Langfuse:PublicKey"] is not { Length: > 0 } publicKey ||
            settings["Langfuse:SecretKey"] is not { Length: > 0 } secretKey)
            return new EvaluationSnapshot(dataset, "unavailable", []);

        var key = $"evaluation:{dataset}";
        try
        {
            return await cache.GetOrCreateAsync(key, async token =>
            {
                using var client = clients.CreateClient("langfuse-evaluations");
                client.BaseAddress = host;
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{publicKey}:{secretKey}")));
                var latest = await FetchAsync(client, dataset, token);
                fallback.Set(key, latest, TimeSpan.FromHours(12));
                return latest;
            }, CacheOptions, cancellationToken: cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is
            HttpRequestException or JsonException or TaskCanceledException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            return fallback.TryGetValue<EvaluationSnapshot>(key, out var prior) && prior is not null
                ? prior with { State = "cached" } : new EvaluationSnapshot(dataset, "unavailable", []);
        }
    }

    private static async Task<EvaluationSnapshot> FetchAsync(HttpClient client, string dataset, CancellationToken token)
    {
        using var descriptor = await client.GetAsync($"/api/public/v2/datasets/{Uri.EscapeDataString(dataset)}", token);
        if (descriptor.StatusCode == HttpStatusCode.NotFound)
            return new EvaluationSnapshot(dataset, "live", []);
        descriptor.EnsureSuccessStatusCode();
        var selected = await descriptor.Content.ReadFromJsonAsync<Dataset>(token);
        if (string.IsNullOrWhiteSpace(selected?.Id))
            return new EvaluationSnapshot(dataset, "live", []);

        var since = DateTimeOffset.UtcNow.AddDays(-30).ToString("O", CultureInfo.InvariantCulture);
        var index = QueryHelpers.AddQueryString("/api/public/experiments", new Dictionary<string, string?>
        {
            ["fromStartTime"] = since,
            ["datasetId"] = selected.Id,
            ["fields"] = "core,metadata",
            ["limit"] = "6"
        });
        var catalog = await client.GetFromJsonAsync<Page<Experiment>>(index, token);
        var records = await Task.WhenAll((catalog?.Data ?? []).Select(run => FetchRunAsync(client, run, since, token)));
        return new EvaluationSnapshot(dataset, "live", records);
    }

    private static async Task<EvaluationRun> FetchRunAsync(HttpClient client, Experiment run, string since, CancellationToken token)
    {
        var examples = new List<EvaluationExample>();
        string? cursor = null;
        for (var index = 0; index < 3; index++)
        {
            var url = QueryHelpers.AddQueryString("/api/public/experiment-items", new Dictionary<string, string?>
            {
                ["fromStartTime"] = since,
                ["experimentId"] = run.Id,
                ["fields"] = "core,dataset,scores",
                ["limit"] = "100",
                ["cursor"] = cursor
            });
            var items = await client.GetFromJsonAsync<Page<ExperimentItem>>(url, token);
            foreach (var item in items?.Data ?? [])
            {
                var scores = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var score in item.Scores ?? [])
                {
                    var value = score.Value.ValueKind switch
                    {
                        JsonValueKind.True => 1d,
                        JsonValueKind.False => 0d,
                        JsonValueKind.Number when score.Value.TryGetDouble(out var number) => number,
                        _ => double.NaN
                    };
                    if (double.IsFinite(value) && Metrics.Contains(score.Name, StringComparer.Ordinal))
                        scores.TryAdd(score.Name, value);
                }
                examples.Add(new EvaluationExample(item.ExperimentItemId, item.TraceId, scores));
            }
            cursor = items?.Meta?.NextCursor ?? items?.Pagination?.NextCursor;
            if (string.IsNullOrWhiteSpace(cursor))
                break;
        }
        var averages = examples.SelectMany(example => example.Scores).GroupBy(score => score.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Average(value => value.Value), StringComparer.Ordinal);
        var target = run.Metadata is { ValueKind: JsonValueKind.Object } meta && meta.TryGetProperty("target", out var name)
            ? name.GetString() : null;
        target ??= run.Name.Contains("baseline", StringComparison.OrdinalIgnoreCase) ? "baseline" : "agentic";
        return new EvaluationRun(run.Name, target, run.StartTime, averages, examples);
    }

    private sealed record Dataset(string Id);
    private sealed record Page<T>(T[] Data, Cursor? Meta, Cursor? Pagination);
    private sealed record Cursor(string? NextCursor);
    private sealed record Experiment(string Id, string Name, DateTimeOffset StartTime, JsonElement? Metadata);
    private sealed record ExperimentItem(string ExperimentItemId, string TraceId, Score[]? Scores);
    private sealed record Score(string Name, JsonElement Value);
}

public sealed record EvaluationSnapshot(string Dataset, string State, IReadOnlyList<EvaluationRun> Runs);
public sealed record EvaluationRun(string Name, string Target, DateTimeOffset StartTime,
    IReadOnlyDictionary<string, double> Metrics, IReadOnlyList<EvaluationExample> Examples);
public sealed record EvaluationExample(string Id, string TraceId, IReadOnlyDictionary<string, double> Scores);
