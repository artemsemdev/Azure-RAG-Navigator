using RAGNavigator.Knowledge.Models;

namespace RAGNavigator.Knowledge.Interfaces;

public interface IDocumentChunker
{
    IReadOnlyList<DocumentChunk> Chunk(string content, string fileName, string documentTitle);
}
