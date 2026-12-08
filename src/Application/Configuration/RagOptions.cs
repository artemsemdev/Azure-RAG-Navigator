using System.ComponentModel.DataAnnotations;

namespace RAGNavigator.Application.Configuration;

public sealed class RagOptions
{
    public const string SectionName = "Rag";

    [Range(1, 50)]
    public int TopK { get; set; } = 5;

    [Range(1, 50)]
    public int CandidatePoolSize { get; set; } = 50;

    [Range(0, 4)]
    public double MinimumRerankerScore { get; set; } = 0.1;
}
