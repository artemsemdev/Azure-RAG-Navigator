using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

internal static class LangfuseResources
{
    public static void AddLangfuse<T>(this IDistributedApplicationBuilder app, IResourceBuilder<T> agent, IResourceBuilder<DotnetProjectResource> frontend)
        where T : IResourceWithEnvironment
    {
        if (!app.Configuration.GetValue("Features:LlmOps", false))
            return;

        var profile = app.Configuration.GetValue("Langfuse:Profile", "local");
        if (profile is not ("local" or "ci"))
            throw new InvalidOperationException("The Aspire Langfuse profile must be local or ci.");
        var persist = profile == "local";
        var port = app.Configuration.GetValue("Langfuse:Port", 34300);
        var host = $"http://127.0.0.1:{port}";
        var postgresPassword = Secret(app, "postgres-password", persist);
        var clickhousePassword = Secret(app, "clickhouse-password", persist);
        var redisPassword = Secret(app, "redis-password", persist);
        var storagePassword = Secret(app, "storage-password", persist);
        var sessionSecret = Secret(app, "session-secret", persist);
        var salt = Secret(app, "salt", persist);
        var encryptionKey = Secret(app, "encryption-key", persist);
        var maskSalt = Secret(app, "mask-salt", persist);
        var publicKey = Secret(app, "public-key", persist);
        var secretKey = Secret(app, "secret-key", persist);
        var adminPassword = Secret(app, "admin-password", persist);

        var postgres = app.AddContainer("lf-postgres", "postgres", "17")
            .WithImageSHA256("97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9")
            .WithContainerNetworkAlias("lf-postgres")
            .WithEnvironment("POSTGRES_USER", "langfuse")
            .WithEnvironment("POSTGRES_DB", "langfuse")
            .WithEnvironment("POSTGRES_PASSWORD", postgresPassword);
        var clickhouse = app.AddContainer("lf-clickhouse", "clickhouse/clickhouse-server", "26.3.62.3")
            .WithImageSHA256("de3e47c64078aa196dae2349e048fc98ba81947f651f5c20e06e46baea8ae40a")
            .WithContainerNetworkAlias("lf-clickhouse")
            .WithContainerRuntimeArgs("--user", "101:101")
            .WithEnvironment("CLICKHOUSE_USER", "langfuse")
            .WithEnvironment("CLICKHOUSE_PASSWORD", clickhousePassword);
        var redis = app.AddContainer("lf-redis", "redis", "7")
            .WithImageSHA256("6b645a37f49b0546582468706b32e71a8b7fbb5ba4583d0f9e27a8004716b738")
            .WithContainerNetworkAlias("lf-redis")
            .WithArgs("--requirepass", redisPassword.Resource, "--maxmemory-policy", "noeviction");
        var storage = app.AddContainer("lf-storage", "chainguard/minio", "latest")
            .WithImageRegistry("cgr.dev")
            .WithImageSHA256("b76ffa2ab2e8ce1e2616995370c6c512c8acca40643f3c4240be6b1a67ae504c")
            .WithContainerNetworkAlias("lf-storage")
            .WithEnvironment("MINIO_ROOT_USER", "langfuse")
            .WithEnvironment("MINIO_ROOT_PASSWORD", storagePassword)
            .WithEnvironment("MINIO_UPDATE", "off")
            .WithEntrypoint("sh")
            .WithArgs("-c", "mkdir -p /data/langfuse && exec minio server --address :9000 /data");
        if (persist)
        {
            postgres.WithVolume("rag-navigator-langfuse-postgres", "/var/lib/postgresql/data");
            clickhouse.WithVolume("rag-navigator-langfuse-clickhouse", "/var/lib/clickhouse");
            redis.WithVolume("rag-navigator-langfuse-redis", "/data");
            storage.WithVolume("rag-navigator-langfuse-storage", "/data");
        }

        var web = Configure(app.AddContainer("langfuse", "langfuse/langfuse", "4.94.0")
                .WithImageSHA256("6a08d0f90e11e05149197117602735d9aaa98c30eeeb445bc1844538f499aa67"))
            .WithEnvironment("LANGFUSE_INIT_ORG_ID", "rag-navigator")
            .WithEnvironment("LANGFUSE_INIT_ORG_NAME", "RAG Navigator")
            .WithEnvironment("LANGFUSE_INIT_PROJECT_ID", $"rag-navigator-{profile}")
            .WithEnvironment("LANGFUSE_INIT_PROJECT_NAME", $"rag-navigator-{profile}")
            .WithEnvironment("LANGFUSE_INIT_PROJECT_PUBLIC_KEY", $"pk-lf-{publicKey}")
            .WithEnvironment("LANGFUSE_INIT_PROJECT_SECRET_KEY", $"sk-lf-{secretKey}")
            .WithEnvironment("LANGFUSE_INIT_USER_EMAIL", "langfuse@ragnavigator.invalid")
            .WithEnvironment("LANGFUSE_INIT_USER_NAME", "RAG Navigator")
            .WithEnvironment("LANGFUSE_INIT_USER_PASSWORD", adminPassword)
            .WithEnvironment("AUTH_DISABLE_SIGNUP", "true")
            .WithHttpEndpoint(port: port, targetPort: 3000, name: "http")
            .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
            .WithHttpHealthCheck("/api/public/health");
        Configure(app.AddContainer("langfuse-worker", "langfuse/langfuse-worker", "4.94.0")
                .WithImageSHA256("32b94b87c99ad51375e5dddf15c57f572e3d8a59aa602c63e68158c014caad8d"))
            .WaitFor(web);

        frontend.WithEnvironment("Features__LlmOps", "true")
            .WithEnvironment("Langfuse__ApiUrl", host)
            .WithEnvironment("Langfuse__PublicKey", $"pk-lf-{publicKey}")
            .WithEnvironment("Langfuse__SecretKey", $"sk-lf-{secretKey}")
            .WithEnvironment("Langfuse__TraceBaseUrl", $"{host}/project/rag-navigator-{profile}/traces/")
            .WithEnvironment("Langfuse__DatasetName", app.Configuration["Langfuse:DatasetName"] ?? "rag-navigator-golden-v2");

        agent.WithEnvironment("LANGFUSE_HOST", host)
            .WithEnvironment("LANGFUSE_PUBLIC_KEY", $"pk-lf-{publicKey}")
            .WithEnvironment("LANGFUSE_SECRET_KEY", $"sk-lf-{secretKey}")
            .WithEnvironment("LANGFUSE_MASK_SALT", maskSalt)
            .WithEnvironment("LANGFUSE_ENVIRONMENT", profile)
            .WithEnvironment("LANGFUSE_TRACING_ENABLED", app.Configuration["LANGFUSE_TRACING_ENABLED"] ?? "true");

        IResourceBuilder<ContainerResource> Configure(IResourceBuilder<ContainerResource> container) =>
            container.WithImageRegistry("docker.langfuse.com")
                .WithContainerRuntimeArgs("--restart", "on-failure:10")
                .WaitFor(postgres).WaitFor(clickhouse).WaitFor(redis).WaitFor(storage)
                .WithEnvironment("DATABASE_URL", $"postgresql://langfuse:{postgresPassword}@lf-postgres:5432/langfuse")
                .WithEnvironment("NEXTAUTH_URL", host)
                .WithEnvironment("NEXTAUTH_SECRET", sessionSecret)
                .WithEnvironment("SALT", salt)
                .WithEnvironment("ENCRYPTION_KEY", encryptionKey)
                .WithEnvironment("TELEMETRY_ENABLED", "false")
                .WithEnvironment("CLICKHOUSE_MIGRATION_URL", "clickhouse://lf-clickhouse:9000")
                .WithEnvironment("CLICKHOUSE_URL", "http://lf-clickhouse:8123")
                .WithEnvironment("CLICKHOUSE_USER", "langfuse")
                .WithEnvironment("CLICKHOUSE_PASSWORD", clickhousePassword)
                .WithEnvironment("CLICKHOUSE_CLUSTER_ENABLED", "false")
                .WithEnvironment("REDIS_HOST", "lf-redis")
                .WithEnvironment("REDIS_AUTH", redisPassword)
                .WithEnvironment("REDIS_TLS_ENABLED", "false")
                .WithEnvironment("LANGFUSE_S3_EVENT_UPLOAD_BUCKET", "langfuse")
                .WithEnvironment("LANGFUSE_S3_EVENT_UPLOAD_ENDPOINT", "http://lf-storage:9000")
                .WithEnvironment("LANGFUSE_S3_EVENT_UPLOAD_REGION", "auto")
                .WithEnvironment("LANGFUSE_S3_EVENT_UPLOAD_FORCE_PATH_STYLE", "true")
                .WithEnvironment("LANGFUSE_S3_EVENT_UPLOAD_ACCESS_KEY_ID", "langfuse")
                .WithEnvironment("LANGFUSE_S3_EVENT_UPLOAD_SECRET_ACCESS_KEY", storagePassword);
    }

    private static IResourceBuilder<ParameterResource> Secret(
        IDistributedApplicationBuilder app, string name, bool persist) =>
        app.AddParameter($"langfuse-{name}",
            new GenerateParameterDefault { MinLength = 64, Lower = false, Upper = false, Numeric = true, Special = false },
            persist: persist, secret: true);
}
