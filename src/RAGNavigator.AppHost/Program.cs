using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Configuration;
using RAGNavigator.Knowledge.Search.Postgres;

var builder = DistributedApplication.CreateBuilder(args);

var mode = builder.Configuration["RAGNAV_MODE"] ?? builder.Configuration["Parameters:runtime-mode"];
if (string.Equals(mode, "offline", StringComparison.OrdinalIgnoreCase))
{
    builder.AddProject<Projects.RAGNavigator_Web>("web")
        .WithEnvironment("RAGNAV_MODE", "offline")
        .WithHttpEndpoint(name: "http")
        .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
        .WithHttpHealthCheck("/health");
    builder.AddProject<Projects.RAGNavigator_Knowledge_Service>("knowledge-service")
        .WithEnvironment("RAGNAV_MODE", "offline")
        .WithHttpEndpoint(name: "http")
        .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
        .WithHttpHealthCheck("/health");

    await builder.Build().RunAsync();
    return;
}

var adminKey = builder.AddParameter(
    "local-admin-key",
    new GenerateParameterDefault { MinLength = 32 },
    secret: true,
    persist: true);

var web = builder.AddProject<Projects.RAGNavigator_Web>("web")
    .WithEnvironment("Runtime__Profile", "local")
    .WithEnvironment("Security__AdminApiKey", adminKey)
    .WithHttpEndpoint(name: "http")
    .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
    .WithHttpHealthCheck("/health");

var postgresPassword = builder.AddParameter(
    "local-postgres-password",
    new GenerateParameterDefault { MinLength = 32 },
    secret: true,
    persist: true);
var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithImage(PostgresRuntime.Image, PostgresRuntime.Tag)
    .WithImageSHA256(PostgresRuntime.Digest);
if (builder.Configuration.GetValue("Postgres:Persist", true))
    postgres.WithVolume("rag-navigator-local-pg17", "/var/lib/postgresql/data");
postgres.WithEndpoint("tcp", endpoint => endpoint.TargetHost = "127.0.0.1");
var knowledge = postgres.AddDatabase("knowledge");
var mcpToken = builder.AddParameter(
    "local-mcp-token",
    new GenerateParameterDefault { MinLength = 32 },
    secret: true,
    persist: true);
var knowledgeService = builder.AddProject<Projects.RAGNavigator_Knowledge_Service>("knowledge-service")
    .WithEnvironment("Security__AdminApiKey", adminKey)
    .WithEnvironment("Security__McpBearerToken", mcpToken)
    .WithReference(knowledge)
    .WaitFor(knowledge)
    .WithHttpEndpoint(name: "http")
    .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
    .WithHttpHealthCheck("/health");
web.WithReference(knowledge)
    .WithEnvironment("Knowledge__Endpoint", knowledgeService.GetEndpoint("http"))
    .WaitFor(knowledgeService);

var reasoning = builder.Configuration["MODEL_CHAT_REASONING"] ?? "qwen3:4b";
var fast = builder.Configuration["MODEL_CHAT_FAST"] ?? "qwen3:4b";
var embeddings = builder.Configuration["MODEL_EMBEDDINGS"] ?? "qwen3-embedding:0.6b";
web.WithEnvironment("MODEL_CHAT_REASONING", reasoning)
    .WithEnvironment("MODEL_CHAT_FAST", fast)
    .WithEnvironment("MODEL_EMBEDDINGS", embeddings);
knowledgeService.WithEnvironment("MODEL_EMBEDDINGS", embeddings);

if (builder.Configuration.GetValue("Ollama:UseContainer", OperatingSystem.IsLinux()))
{
    var ollama = builder.AddOllama("ollama")
        .WithImageSHA256("8079c3b9ed3c128e1eb2f5f59157f5ad895b7050eb8a9fcd4c06f496b282c3fd")
        .WithDataVolume();
    ollama.WithEndpoint(ollama.Resource.PrimaryEndpoint.EndpointName, endpoint => endpoint.TargetHost = "127.0.0.1");

    foreach (var model in new[] { reasoning, fast, embeddings }.Distinct(StringComparer.Ordinal))
        ollama.AddModel(model);

    web.WithEnvironment("OLLAMA_ENDPOINT", ollama.Resource.PrimaryEndpoint);
    knowledgeService.WithEnvironment("OLLAMA_ENDPOINT", ollama.Resource.PrimaryEndpoint);
}
else
{
    var endpoint = builder.AddParameter(
        "ollama-endpoint", builder.Configuration["OLLAMA_ENDPOINT"] ?? "http://127.0.0.1:11434");
    web.WithEnvironment("OLLAMA_ENDPOINT", endpoint);
    knowledgeService.WithEnvironment("OLLAMA_ENDPOINT", endpoint);
}

await builder.Build().RunAsync();
