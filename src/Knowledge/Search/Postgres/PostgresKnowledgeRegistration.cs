using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Services;

namespace RAGNavigator.Knowledge.Search.Postgres;

public static class PostgresKnowledgeRegistration
{
    public static void AddPostgresKnowledge(this IServiceCollection services, string connectionString, bool ownsIngestion, PostgresEmbeddingProfile profile, int efSearch)
    {
        if (efSearch is < 40 or > 1000)
            throw new InvalidOperationException("Postgres:HnswEfSearch must be between 40 and 1000.");
        services.AddSingleton(profile);
        services.AddSingleton(_ =>
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Options = FormattableString.Invariant($"-c hnsw.iterative_scan=strict_order -c hnsw.ef_search={efSearch}"),
            };
            return NpgsqlDataSource.Create(settings.ConnectionString);
        });
        services.AddSingleton<PostgresRetrievalBackend>();
        services.AddSingleton(sp => new PostgresSearchIndex(sp.GetRequiredService<NpgsqlDataSource>(), profile, ownsIngestion));
        services.AddHostedService(sp => sp.GetRequiredService<PostgresSearchIndex>());
        services.AddSingleton<IMcpKnowledgeReader, PostgresMcpKnowledgeReader>();
        services.AddSingleton<IDocumentChunkReader>(sp => sp.GetRequiredService<PostgresSearchIndex>());
        services.AddSingleton<ISearchIndexService>(sp => sp.GetRequiredService<PostgresSearchIndex>());
        if (ownsIngestion)
        {
            services.AddSingleton<IIncrementalSearchIndex>(sp => sp.GetRequiredService<PostgresSearchIndex>());
            services.AddSingleton<IIndexAliasManager, PostgresIndexAliases>();
            services.AddSingleton<PostgresProfileRebuild>();
            services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
            services.AddSingleton<DocumentProcessor>();
        }
    }
}
