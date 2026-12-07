using NetArchTest.Rules;
using RAGNavigator.Knowledge.Services;
using Xunit;

namespace RAGNavigator.Tests;

public class KnowledgeArchitectureTests
{
    [Fact]
    public void Knowledge_DoesNotDependOnItsHostsOrAspNetCore()
    {
        var knowledge = typeof(DocumentProcessor).Assembly;
        var result = Types.InAssembly(knowledge)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.AspNetCore", "RAGNavigator.Web", "RAGNavigator.Application")
            .GetResult();

        Assert.True(result.IsSuccessful);
        Assert.DoesNotContain(knowledge.GetReferencedAssemblies(),
            reference => reference.Name?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true);
    }
}
