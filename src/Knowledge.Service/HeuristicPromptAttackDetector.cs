using RAGNavigator.Application.Services;
using RAGNavigator.Knowledge.Interfaces;

namespace RAGNavigator.Knowledge.Service;

internal sealed class HeuristicPromptAttackDetector : IPromptAttackDetector
{
    public bool IsSuspicious(string content) => InputSanitizer.Sanitize(content).IsSuspicious;
}
