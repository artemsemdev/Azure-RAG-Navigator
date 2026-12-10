using System.Security.Cryptography;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.Python;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using RAGNavigator.Knowledge.Search.Postgres;
using RAGNavigator.AppHost;

var builder = DistributedApplication.CreateBuilder(args);

var contextual = builder.Configuration.GetValue("Features:ContextualRetrieval", false);
var mode = builder.Configuration["RAGNAV_MODE"] ?? builder.Configuration["Parameters:runtime-mode"];
if (string.Equals(mode, "offline", StringComparison.OrdinalIgnoreCase))
{
    var offlineWeb = builder.AddDotnetProject("web", "../Web/RAGNavigator.Web.csproj")
        .WithEnvironment("RAGNAV_MODE", "offline")
        .WithHttpEndpoint(name: "http")
        .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
        .WithHttpHealthCheck("/health");
    var offlineKnowledge = builder.AddDotnetProject("knowledge-service", "../Knowledge.Service/RAGNavigator.Knowledge.Service.csproj")
        .WithEnvironment("RAGNAV_MODE", "offline")
        .WithEnvironment("Features__ContextualRetrieval", contextual ? "true" : "false")
        .WithHttpEndpoint(name: "http")
        .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
        .WithHttpHealthCheck("/health");

    if (builder.Configuration["Chunking:TokenizerPath"] is { Length: > 0 } tokenizer)
        offlineKnowledge.WithEnvironment("Chunking__TokenizerPath", Path.GetFullPath(tokenizer));
    var offlineAgent = AddAgent(builder)
        .WithEnvironment("RAGNAV_MODE", "offline")
        .WithEnvironment("KNOWLEDGE_ENDPOINT", offlineKnowledge.GetEndpoint("http"))
        .WaitFor(offlineKnowledge);
    if (builder.Configuration.GetValue("Features:Demo", false))
        offlineAgent.WithEnvironment("AGENT_DEMO_THREADS", "true");
    offlineWeb.WithEnvironment("Knowledge__Endpoint", offlineKnowledge.GetEndpoint("http"));
    ConnectChat(builder, offlineWeb, offlineAgent, persist: false);
    builder.AddLangfuse(offlineAgent, offlineWeb);

    await builder.Build().RunAsync();
    return;
}

var web = builder.AddDotnetProject("web", "../Web/RAGNavigator.Web.csproj")
    .WithEnvironment("Runtime__Profile", "local")
    .WithHttpEndpoint(name: "http")
    .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
    .WithHttpHealthCheck("/health");

if (builder.Configuration.GetValue<int?>("Endpoints:WebPort") is { } webPort)
    web.WithEndpoint("http", endpoint => endpoint.Port = webPort);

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
var checkpoints = postgres.AddDatabase("checkpoints");
var mcpToken = builder.AddParameter(
    "local-mcp-token",
    new GenerateParameterDefault { MinLength = 32 },
    secret: true,
    persist: true);
var knowledgeService = builder.AddDotnetProject("knowledge-service", "../Knowledge.Service/RAGNavigator.Knowledge.Service.csproj")
    .WithEnvironment("Security__McpBearerToken", mcpToken)
    .WithReference(knowledge)
    .WaitFor(knowledge)
    .WithHttpEndpoint(name: "http")
    .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
    .WithHttpHealthCheck("/health");
if (builder.Configuration.GetValue<int?>("Endpoints:KnowledgePort") is { } knowledgePort)
    knowledgeService.WithEndpoint("http", endpoint => endpoint.Port = knowledgePort);

var agentToken = builder.AddParameter(
    "local-agent-token",
    new GenerateParameterDefault { MinLength = 32 },
    secret: true,
    persist: true);
var agent = AddAgent(builder)
    .WithReference(checkpoints)
    .WaitFor(checkpoints)
    .WithEnvironment("KNOWLEDGE_ENDPOINT", knowledgeService.GetEndpoint("http"))
    .WithEnvironment("KNOWLEDGE_MCP_TOKEN", mcpToken)
    .WithEnvironment("AGENT_API_TOKEN", agentToken)
    .WaitFor(knowledgeService);
if (builder.ConnectIdentity(web) is { } authority)
{
    using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var privateKey = builder.AddParameter("caller-signing-key",
        Convert.ToBase64String(signingKey.ExportPkcs8PrivateKey()), secret: true);
    var publicKey = Convert.ToBase64String(signingKey.ExportSubjectPublicKeyInfo());
    web.WithEnvironment("Security__AuthMode", "Oidc")
        .WithEnvironment("Security__Jwt__Authority", authority)
        .WithEnvironment("Security__Jwt__Audience", builder.Configuration["OIDC_CLIENT_ID"] ?? "ragnav")
        .WithEnvironment("Security__Jwt__AdminRoles__0", "Admin")
        .WithEnvironment("Security__CallerContextPrivateKey", privateKey);
    agent.WithEnvironment("CALLER_CONTEXT_PUBLIC_KEY", publicKey);
    knowledgeService.WithEnvironment("Security__CallerContextPublicKey", publicKey);
}
else if (!string.IsNullOrEmpty(builder.Configuration["Parameters:local-admin-key"]))
{
    knowledgeService.WithEnvironment("Security__AdminApiKey", builder.AddParameter("local-admin-key", secret: true));
}
ConnectChat(builder, web, agent, persist: true);
builder.AddLangfuse(agent, web);
if (contextual)
    knowledgeService.WithEnvironment("Features__ContextualRetrieval", "true");
string[] sharedNames = ["Chunking:Strategy", "Ollama:EmbeddingDimensions", "Postgres:VectorCompression", "Postgres:HnswEfSearch"];
var sharedSettings = sharedNames.Select(name => (Name: name.Replace(":", "__", StringComparison.Ordinal), Value: builder.Configuration[name]))
    .Where(setting => setting.Value is not null);
foreach (var (name, value) in sharedSettings)
    knowledgeService.WithEnvironment(name, value);
string[] chunkingNames = ["TokenizerPath", "TargetTokens", "OverlapTokens"];
var chunkingSettings = chunkingNames.Select(name => (Name: name, Value: builder.Configuration[$"Chunking:{name}"]))
    .Where(setting => setting.Value is not null);
foreach (var (name, value) in chunkingSettings)
    knowledgeService.WithEnvironment($"Chunking__{name}", value);
web.WithEnvironment("Knowledge__Endpoint", knowledgeService.GetEndpoint("http"))
    .WithEnvironment("Knowledge__McpToken", mcpToken)
    .WaitFor(knowledgeService);

if (builder.Configuration.GetValue("Features:Reranker", false))
{
    const string defaultModel = "cross-encoder/ms-marco-MiniLM-L6-v2";
    var model = builder.Configuration["RERANKER_MODEL"] ?? defaultModel;
    var revision = builder.Configuration["RERANKER_REVISION"] ??
        (model == defaultModel ? "233902d25c440f23af6f7d6e94d2946bac0bee0a" : null);
    if (revision is null)
        throw new InvalidOperationException("Set RERANKER_REVISION when using a custom reranker model.");

    var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    var tei = builder.AddContainer("reranker", "huggingface/text-embeddings-inference")
        .WithImageRegistry("ghcr.io")
        .WithImageTag(arm ? "cpu-arm64-1.10" : "cpu-1.10")
        .WithImageSHA256(arm
            ? "87deff984691099dd5339bfb9dea0da0cd70536915fd4b7369cc6fdf01163f81"
            : "65757d88b73e0a897d63716e4069116e90789b3dd7524dab420133f175e3718f")
        .WithVolume("rag-navigator-local-tei", "/data")
        .WithArgs("--model-id", model, "--revision", revision, "--auto-truncate")
        .WithEnvironment("HF_HUB_DISABLE_TELEMETRY", "1")
        .WithHttpEndpoint(targetPort: 80, name: "http")
        .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
        .WithHttpHealthCheck("/health");
    knowledgeService.WithEnvironment("Features__Reranker", "true")
        .WithEnvironment("Reranker__Endpoint", tei.GetEndpoint("http")).WaitFor(tei);
}

var fast = builder.Configuration["MODEL_CHAT_FAST"] ?? "qwen3:4b";
var agentReasoning = builder.Configuration["MODEL_CHAT_REASONING"] ?? "qwen3:8b";
var embeddings = builder.Configuration["MODEL_EMBEDDINGS"] ?? "qwen3-embedding:0.6b";
agent.WithEnvironment("MODEL_CHAT_REASONING", agentReasoning).WithEnvironment("MODEL_CHAT_FAST", fast);
knowledgeService.WithEnvironment("MODEL_EMBEDDINGS", embeddings)
    .WithEnvironment("MODEL_CHAT_FAST", fast);

if (builder.Configuration.GetValue("Ollama:UseContainer", OperatingSystem.IsLinux()))
{
    var ollama = builder.AddOllama("ollama")
        .WithImageSHA256("8079c3b9ed3c128e1eb2f5f59157f5ad895b7050eb8a9fcd4c06f496b282c3fd")
        .WithDataVolume();
    ollama.WithEndpoint(ollama.Resource.PrimaryEndpoint.EndpointName, endpoint => endpoint.TargetHost = "127.0.0.1");

    foreach (var model in new[] { agentReasoning, fast, embeddings }.Distinct(StringComparer.Ordinal))
        ollama.AddModel(model);

    agent.WithEnvironment("OLLAMA_ENDPOINT", ollama.Resource.PrimaryEndpoint);
    knowledgeService.WithEnvironment("OLLAMA_ENDPOINT", ollama.Resource.PrimaryEndpoint);
}
else
{
    var endpoint = builder.AddParameter(
        "ollama-endpoint", builder.Configuration["OLLAMA_ENDPOINT"] ?? "http://127.0.0.1:11434");
    agent.WithEnvironment("OLLAMA_ENDPOINT", endpoint);
    knowledgeService.WithEnvironment("OLLAMA_ENDPOINT", endpoint);
}

await builder.Build().RunAsync();


static void ConnectChat<T>(IDistributedApplicationBuilder app, IResourceBuilder<DotnetProjectResource> web,
    IResourceBuilder<T> agent, bool persist) where T : IResourceWithEnvironment, IResourceWithEndpoints
{
    var token = app.AddParameter("agent-bff-token", new GenerateParameterDefault { MinLength = 32 },
        secret: true, persist: persist);
    agent.WithEnvironment("AGENT_BFF_TOKEN", token);
    var endpoint = agent.GetEndpoint("http");
    if (app.Environment.IsDevelopment() && app.Configuration.GetValue("Features:Inspect", false))
    {
        agent.WithEnvironment("AGENT_DEBUG", "true");
        web.WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development").WithEnvironment("Features__Inspect", "true");
    }
    if (app.Configuration.GetValue("Features:LlmOps", false))
    {
        var port = app.Configuration.GetValue("Langfuse:Port", 34300);
        var profile = app.Configuration.GetValue("Langfuse:Profile", "local");
        var traceUrl = FormattableString.Invariant($"http://127.0.0.1:{port}/project/rag-navigator-{profile}/traces/");
        web.WithEnvironment("Features__LlmOps", "true").WithEnvironment("Langfuse__TraceBaseUrl", traceUrl);
    }
    if (app.Configuration["ASPNETCORE_URLS"] is { } dashboard)
        web.WithEnvironment("Observability__AspireDashboardUrl", dashboard);
    web.WithEnvironment("Agent__BffToken", token).WithEnvironment("Agent__Endpoint", endpoint).WithReference(endpoint);
}

static IResourceBuilder<UvicornAppResource> AddAgent(IDistributedApplicationBuilder app)
{
    var agent = app.AddUvicornApp("agent", "../../agent", "rag_agent.main:app")
        .WithUv(args: ["sync", "--locked"])
        .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
        .WithHttpHealthCheck("/health");
    if (app.Configuration["ASPIRE_DASHBOARD_OTLP_HTTP_ENDPOINT_URL"] is not null)
        agent.WithOtlpExporter(OtlpProtocol.HttpProtobuf);

    return agent;
}
