using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using RAGNavigator.Knowledge.Interfaces;
using RAGNavigator.Knowledge.Services;

namespace RAGNavigator.Knowledge.Search.Postgres;

public static class PostgresKnowledgeRegistration
{
    public static void AddPostgresKnowledge(this IServiceCollection services, string connectionString, bool ownsIngestion)
    {
        services.AddSingleton(_ =>
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Options = "-c hnsw.iterative_scan=strict_order -c hnsw.ef_search=100",
            };
            return NpgsqlDataSource.Create(settings.ConnectionString);
        });
        services.AddSingleton<PostgresRetrievalBackend>();
        services.AddSingleton<IRetrievalBackend>(sp => sp.GetRequiredService<PostgresRetrievalBackend>());
        services.TryAddSingleton<IRetrievalService>(sp => sp.GetRequiredService<PostgresRetrievalBackend>());
        services.AddSingleton<PostgresSearchIndex>();
        services.AddSingleton<IMcpKnowledgeReader, PostgresMcpKnowledgeReader>();
        services.AddSingleton<IDocumentChunkReader>(sp => sp.GetRequiredService<PostgresSearchIndex>());
        services.AddSingleton<ISearchIndexService>(sp => sp.GetRequiredService<PostgresSearchIndex>());
        if (ownsIngestion)
        {
            services.AddHostedService(sp => sp.GetRequiredService<PostgresSearchIndex>());
            services.AddSingleton<IIncrementalSearchIndex>(sp => sp.GetRequiredService<PostgresSearchIndex>());
            services.AddSingleton<IIndexAliasManager, PostgresIndexAliases>();
            services.AddSingleton<IDocumentChunker, MarkdownDocumentChunker>();
            services.AddSingleton<DocumentProcessor>();
        }
    }
}
