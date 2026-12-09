using System.Text.RegularExpressions;
using RAGNavigator.Knowledge.Interfaces;

namespace RAGNavigator.Knowledge.Services;

public sealed partial class ContactPiiSanitizer : IPiiContentSanitizer
{
    public string Redact(string content) => Telephone().Replace(Email().Replace(content, "[redacted]"), "[redacted]");

    [GeneratedRegex(@"[\w.+-]+@[\w.-]+\.[a-z]{2,}", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Email();

    [GeneratedRegex(@"\+\d{1,3}[ .-]\d{2,4}[ .-]\d{2,4}[ .-]\d{2,4}", RegexOptions.NonBacktracking)]
    private static partial Regex Telephone();
}
