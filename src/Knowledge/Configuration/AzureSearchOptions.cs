using System.ComponentModel.DataAnnotations;

namespace RAGNavigator.Knowledge.Configuration;

public sealed class AzureSearchOptions
{
    public const string SectionName = "AzureSearch";

    [Required]
    public string Endpoint { get; set; } = string.Empty;

    [Required]
    public string IndexName { get; set; } = "rag-navigator-index";

    [Range(1, 3072)]
    public int VectorDimensions { get; set; } = 1536;

    [AllowedValues("none", "scalar", "binary")]
    public string VectorCompression { get; set; } = "none";

    /// <summary>
    /// Optional API key for local development. When empty, DefaultAzureCredential is used.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;
}
