using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.OpenApi;
using Microsoft.Extensions.FileProviders;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RAGNavigator.Infrastructure;
using RAGNavigator.Knowledge.Observability;
using RAGNavigator.ServiceDefaults;
using RAGNavigator.Web.Agent;
using RAGNavigator.Web.Components;
using RAGNavigator.Web.Configuration;
using RAGNavigator.Web.Documentation;
using RAGNavigator.Web.Endpoints;
using RAGNavigator.Web.Evaluations;
using RAGNavigator.Web.Middleware;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();

builder.Configuration.AddMappedEnvironmentVariables();
var endpointAuth = builder.Configuration.BindEndpointAuthOptions();

builder.Services.AddRazorPages();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<DocumentationCatalog>();
builder.Services.AddOpenApi(options => options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1);
builder.Services.AddProblemDetails();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
var offline = string.Equals(builder.Configuration["RAGNAV_MODE"], "offline", StringComparison.OrdinalIgnoreCase);
var useAzure = builder.Configuration["Runtime:Profile"] switch
{
    null or "local" => false,
    "azure" => true,
    _ => throw new InvalidOperationException("Runtime:Profile must be local or azure.")
};

if (offline)
    builder.Services.AddOfflineServices(builder.Configuration);
else if (useAzure)
    builder.Services.AddRAGNavigatorServices(builder.Configuration);
else
    builder.Services.AddLocalModelServices(builder.Configuration,
        ownsIngestion: string.IsNullOrEmpty(builder.Configuration["Knowledge:Endpoint"]));
builder.Services.AddKnowledgeAdminClient(builder.Configuration);
builder.Services.AddSourceLibraryClient(builder.Configuration);
builder.Services.AddEndpointAuthentication(endpointAuth, builder.Environment);
builder.AddServiceDefaults();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<ChatOwner>();
AgentClient.Register(builder.Services, builder.Configuration);
EvaluationReader.Register(builder.Services);
var telemetry = builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter(RagTelemetry.MeterName, RagTelemetry.ModelSourceName))
    .WithTracing(tracing => tracing.AddSource(RagTelemetry.ActivitySourceName, RagTelemetry.ModelSourceName));
var azureMonitorConnection = builder.Configuration["Observability:ApplicationInsightsConnectionString"];
if (useAzure && !string.IsNullOrWhiteSpace(azureMonitorConnection))
    telemetry.UseAzureMonitor(options => options.ConnectionString = azureMonitorConnection);
builder.Services.AddEndpointRateLimiting();

var app = builder.Build();

app.UseSecurityHeaders();
app.UseExceptionHandler();
app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"),
    api => api.UseStatusCodePages());

if (!app.Environment.IsDevelopment())
    app.UseHsts();
if (useAzure)
    app.UseHttpsRedirection();

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();

if (endpointAuth.UseBearer)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.UseAntiforgery();
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "Diagrams")),
    RequestPath = "/diagrams"
});
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapDefaultEndpoints();
app.MapRazorPages();
app.MapOpenApi();
if (app.Environment.IsDevelopment())
{
    app.MapScalarApiReference(options =>
    {
        options.WithTitle("RAG Navigator API").WithNonce().DisableAgent();
        options.ShowDeveloperTools = DeveloperToolsVisibility.Never;
    });
}

app.MapChatEndpoints(endpointAuth);
app.MapAgentEndpoints(endpointAuth);
app.MapSourceEndpoints(endpointAuth);
app.MapEvaluationEndpoints(endpointAuth);
app.MapIndexEndpoints(endpointAuth, offline);
app.Run();

// Required for WebApplicationFactory<Program> in integration tests
public partial class Program { }
