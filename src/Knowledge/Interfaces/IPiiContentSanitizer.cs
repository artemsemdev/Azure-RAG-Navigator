namespace RAGNavigator.Knowledge.Interfaces;

public interface IPiiContentSanitizer
{
    string Redact(string content);
}
