using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Http.Resilience;
using RAGNavigator.Contracts;

namespace RAGNavigator.Web.Agent;

internal sealed class AgentClient(HttpClient client, IConfiguration configuration, CallerContextSigner signer)
{
    public static void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<CallerContextSigner>();
#pragma warning disable EXTEXP0001 // Replace the default pipeline so streaming POSTs have exactly one attempt.
        services.AddHttpClient<AgentClient>(client =>
            client.BaseAddress = new Uri(configuration["Agent:Endpoint"] ?? "https+http://agent"))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                MaxResponseDrainSize = 0
            })
            .RemoveAllResilienceHandlers()
            .AddStandardResilienceHandler(options =>
            {
                options.Retry.DisableForUnsafeHttpMethods();
                var shouldHandle = options.CircuitBreaker.ShouldHandle;
                // A 503 with Retry-After signals explicit Agent admission backpressure.
                options.CircuitBreaker.ShouldHandle = args =>
                    args.Outcome.Result is { StatusCode: HttpStatusCode.ServiceUnavailable, Headers.RetryAfter: not null }
                        ? ValueTask.FromResult(false)
                        : shouldHandle(args);
            });
#pragma warning restore EXTEXP0001
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string owner,
        object? body, string? cursor, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration["Agent:BffToken"]);
        request.Headers.Add("X-Bff-Owner", owner);
        if (signer.ForOwner(owner) is { } caller)
            request.Headers.Add(SignedCallerContext.HeaderName, caller);
        if (cursor is not null)
            request.Headers.Add("Last-Event-ID", cursor);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}
