using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace RAGNavigator.Web.Configuration;

public static partial class RateLimitingExtensions
{
    internal sealed class ChatStream;

    public static IServiceCollection AddEndpointRateLimiting(this IServiceCollection services)
    {
        services.AddSingleton(_ => PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetConcurrencyLimiter(Caller(context), _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = context.User.IsInRole("Admin") ? 4 : 2,
                QueueLimit = 0
            })));

        services.AddRateLimiter(options =>
        {
            options.AddPolicy("chat", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: Caller(context),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = context.User.IsInRole("Admin") ? 40 : 20,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                var delay = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry)
                    ? Math.Ceiling(retry.TotalSeconds)
                    : 1;
                Reject(context.HttpContext, delay);
                return ValueTask.CompletedTask;
            };
        });

        return services;
    }

    internal static async Task LimitChatStreams(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<ChatStream>() is null)
        {
            await next(context);
            return;
        }

        var limiter = context.RequestServices.GetRequiredService<PartitionedRateLimiter<HttpContext>>();
        using var lease = limiter.AttemptAcquire(context);
        if (!lease.IsAcquired)
        {
            Reject(context, 1);
            return;
        }

        await next(context);
    }

    private static string Caller(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true &&
            (context.User.FindFirst(ClaimTypes.NameIdentifier) ?? context.User.FindFirst("sub")) is { } subject)
            return $"user:{subject.Issuer}:{subject.Value}";

        return $"ip:{context.Connection.RemoteIpAddress}";
    }

    private static void Reject(HttpContext context, double retrySeconds)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = Math.Max(1, retrySeconds).ToString(CultureInfo.InvariantCulture);
        Activity.Current?.SetTag("security.event", "quota_exceeded");
        LogQuotaExceeded(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("RAGNavigator.Security"));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "quota_exceeded at the chat gateway")]
    private static partial void LogQuotaExceeded(ILogger logger);
}
