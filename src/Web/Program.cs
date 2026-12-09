using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.OpenApi;
using Microsoft.Extensions.FileProviders;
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

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
if (endpointAuth.UseOidc)
    builder.Services.AddCascadingAuthenticationState();
builder.Services.AddSingleton<DocumentationCatalog>();
builder.Services.AddOpenApi(options => options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1);
builder.Services.AddProblemDetails();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
var useAzure = builder.Configuration["Runtime:Profile"] switch
{
    null or "local" => false,
    "azure" => true,
    _ => throw new InvalidOperationException("Runtime:Profile must be local or azure.")
};

builder.Services.AddSourceLibraryClient(builder.Configuration);
builder.Services.AddEndpointAuthentication(endpointAuth, builder.Environment, builder.Configuration);
builder.AddServiceDefaults();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<ChatOwner>();
AgentClient.Register(builder.Services, builder.Configuration);
EvaluationReader.Register(builder.Services);
var azureMonitorConnection = builder.Configuration["Observability:ApplicationInsightsConnectionString"];
if (useAzure && !string.IsNullOrWhiteSpace(azureMonitorConnection))
    builder.Services.AddOpenTelemetry().UseAzureMonitor(options => options.ConnectionString = azureMonitorConnection);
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

if (endpointAuth.UseIdentity)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.UseRateLimiter();
app.Use(RateLimitingExtensions.LimitChatStreams);
app.UseAntiforgery();
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "Diagrams")),
    RequestPath = "/diagrams"
});
app.MapStaticAssets();
if (endpointAuth.UseOidc)
    app.MapGet("/signin", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/" },
        [OpenIdConnectDefaults.AuthenticationScheme])).ExcludeFromDescription();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapDefaultEndpoints();
app.MapOpenApi();
if (app.Environment.IsDevelopment())
{
    app.MapScalarApiReference(options =>
    {
        options.WithTitle("RAG Navigator API").WithNonce().DisableAgent();
        options.ShowDeveloperTools = DeveloperToolsVisibility.Never;
    });
}

app.MapAgentEndpoints(endpointAuth);
app.MapKnowledgeAdminEndpoints(endpointAuth);
app.MapSourceEndpoints(endpointAuth);
app.MapEvaluationEndpoints(endpointAuth);
app.MapPlaygroundEndpoints(endpointAuth);
app.Run();

// Required for WebApplicationFactory<Program> in integration tests
public partial class Program { }
