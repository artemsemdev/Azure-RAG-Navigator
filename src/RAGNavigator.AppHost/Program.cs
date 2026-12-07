using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;

var builder = DistributedApplication.CreateBuilder(args);

var adminKey = builder.AddParameter(
    "local-admin-key",
    new GenerateParameterDefault { MinLength = 32 },
    secret: true,
    persist: true);

builder.AddProject<Projects.RAGNavigator_Web>("web")
    .WithEnvironment("Runtime__Profile", "local")
    .WithEnvironment("Security__AdminApiKey", adminKey)
    .WithHttpEndpoint(name: "http")
    .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
    .WithHttpHealthCheck("/health");

await builder.Build().RunAsync();
