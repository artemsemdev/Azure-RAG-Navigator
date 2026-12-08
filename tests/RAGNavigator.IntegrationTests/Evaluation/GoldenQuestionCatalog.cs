using System.Text.Json;

namespace RAGNavigator.Tests.Evaluation;

public static class GoldenQuestionCatalog
{
    public static IReadOnlyList<GoldenQuestion> All { get; } = Load();

    private static List<GoldenQuestion> Load()
    {
        using var stream = typeof(GoldenQuestionCatalog).Assembly.GetManifestResourceStream("GoldenDataset")
            ?? throw new InvalidOperationException("The golden evaluation dataset is missing.");
        using var reader = new StreamReader(stream);
        var questions = new List<GoldenQuestion>();
        while (reader.ReadLine() is { } line)
        {
            using var json = JsonDocument.Parse(line);
            var row = json.RootElement;
            if (!row.TryGetProperty("legacy_retrieval", out var legacy) || !legacy.GetBoolean())
                continue;

            questions.Add(new GoldenQuestion
            {
                Id = row.GetProperty("id").GetString()!,
                Question = row.GetProperty("question").GetString()!,
                ExpectedSourceFiles = row.GetProperty("expected_sources").EnumerateArray()
                    .Select(source => source.GetString()!).ToArray()
            });
        }
        return questions;
    }
}
