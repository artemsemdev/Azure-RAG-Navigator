using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RAGNavigator.Application.Observability;
using RAGNavigator.Infrastructure;
using RAGNavigator.ServiceDefaults;
using RAGNavigator.Web.Configuration;
using RAGNavigator.Web.Endpoints;
using RAGNavigator.Web.Middleware;
using RAGNavigator.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddMappedEnvironmentVariables();
var endpointAuth = builder.Configuration.BindEndpointAuthOptions();

builder.Services.AddRazorPages();
var useAzure = builder.Configuration["Runtime:Profile"] switch
{
    null or "local" => false,
    "azure" => true,
    _ => throw new InvalidOperationException("Runtime:Profile must be local or azure.")
};

if (useAzure)
    builder.Services.AddRAGNavigatorServices(builder.Configuration);
else
    builder.Services.AddLocalModelServices(builder.Configuration);
builder.Services.AddSingleton<DocumentFolderResolver>();
builder.Services.AddEndpointAuthentication(endpointAuth, builder.Environment);
builder.AddServiceDefaults();
var telemetry = builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddMeter(RagTelemetry.MeterName, RagTelemetry.ModelSourceName))
    .WithTracing(tracing => tracing.AddSource(RagTelemetry.ActivitySourceName, RagTelemetry.ModelSourceName));
var azureMonitorConnection = builder.Configuration["Observability:ApplicationInsightsConnectionString"];
if (useAzure && !string.IsNullOrWhiteSpace(azureMonitorConnection))
    telemetry.UseAzureMonitor(options => options.ConnectionString = azureMonitorConnection);
builder.Services.AddEndpointRateLimiting();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(error => error.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { error = "An internal error occurred." });
    }));

    app.UseHsts();
}

if (useAzure)
    app.UseHttpsRedirection();
app.UseSecurityHeaders();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();

if (endpointAuth.UseBearer)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.MapDefaultEndpoints();
app.MapRazorPages();
if (useAzure)
{
    app.MapChatEndpoints(endpointAuth);
    app.MapIndexEndpoints(endpointAuth);
}
else
{
    app.MapPost("/api/chat", LocalBackendUnavailable);
    app.MapPost("/api/index/reindex", LocalBackendUnavailable);
    app.MapGet("/api/index/documents", LocalBackendUnavailable);
}

app.Run();

static IResult LocalBackendUnavailable() =>
    Results.Json(new { error = "Local chat and search are unavailable." },
        statusCode: StatusCodes.Status503ServiceUnavailable);

// Required for WebApplicationFactory<Program> in integration tests
public partial class Program { }
