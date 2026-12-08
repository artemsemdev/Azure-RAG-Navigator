using Microsoft.Extensions.Configuration;

namespace RAGNavigator.Knowledge.Search.Postgres;

public sealed record PostgresRetrievalOptions(string Mode = "hybrid", int CandidatePool = 50, bool RankLifecycle = true)
{
    public static PostgresRetrievalOptions FromConfiguration(IConfiguration configuration)
    {
        var mode = configuration["Postgres:RetrievalMode"] ?? "hybrid";
        var pool = configuration.GetValue("Postgres:CandidatePool", 50);
        if (mode is not ("hybrid" or "vector" or "keyword") || pool is < 5 or > 100)
            throw new InvalidOperationException("Use a valid Postgres retrieval mode and a candidate pool between 5 and 100.");
        return new PostgresRetrievalOptions(mode, pool, configuration.GetValue("Postgres:RankLifecycle", true));
    }
}
