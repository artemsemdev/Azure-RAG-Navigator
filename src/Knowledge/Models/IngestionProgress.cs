namespace RAGNavigator.Knowledge.Models;

public sealed record IngestionProgress(int FilesFound, int FilesProcessed, int FilesFailed, string? LastFailedFile = null);
