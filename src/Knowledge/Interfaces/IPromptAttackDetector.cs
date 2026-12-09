namespace RAGNavigator.Knowledge.Interfaces;

public interface IPromptAttackDetector
{
    bool IsSuspicious(string content);
}
