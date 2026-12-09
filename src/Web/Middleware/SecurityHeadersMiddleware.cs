using Scalar.AspNetCore;

namespace RAGNavigator.Web.Middleware;

/// <summary>
/// Adds OWASP-recommended security headers to every HTTP response.
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;

    public SecurityHeadersMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;

        // Prevent MIME-type sniffing
        headers["X-Content-Type-Options"] = "nosniff";

        // Block clickjacking via iframes
        var diagram = context.Request.Path.StartsWithSegments("/diagrams") &&
            string.Equals(Path.GetExtension(context.Request.Path), ".html", StringComparison.OrdinalIgnoreCase);
        if (!diagram)
            headers["X-Frame-Options"] = "DENY";

        // Control referrer information leakage
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

        // Restrict content sources — allows only same-origin scripts, styles, and connections
        context.Response.OnStarting(() =>
        {
            var scriptSource = context.Items.TryGetValue(ScalarOptions.NonceHttpContextItemKey, out var value)
                && value is string nonce ? $"'self' 'nonce-{nonce}'" : "'self'";
            headers["Content-Security-Policy"] = diagram
                ? "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: blob:; frame-ancestors 'self'; sandbox allow-scripts allow-downloads"
                : $"default-src 'self'; script-src {scriptSource}; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
            return Task.CompletedTask;
        });

        // Opt out of FLoC / Topics tracking
        headers["Permissions-Policy"] = "interest-cohort=()";

        await _next(context);
    }
}

public static class SecurityHeadersMiddlewareExtensions
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.UseMiddleware<SecurityHeadersMiddleware>();
}
