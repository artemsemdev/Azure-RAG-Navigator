using Microsoft.AspNetCore.Authentication;
using RAGNavigator.Knowledge.Service.Mcp;
using System.Security.Cryptography;
using System.Text;

namespace RAGNavigator.Knowledge.Service;

internal sealed class AdminKeyFilter(IConfiguration config) : IEndpointFilter
{
    private readonly string? _adminKey = config["Security:AdminApiKey"];

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!string.IsNullOrEmpty(config["Security:CallerContextPublicKey"]))
        {
            var auth = await context.HttpContext.AuthenticateAsync(LocalMcpAuthentication.SchemeName);
            if (!auth.Succeeded || auth.Principal is not { } principal)
                return TypedResults.Unauthorized();
            if (!principal.IsInRole("Admin"))
                return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
            context.HttpContext.User = principal;
            return await next(context);
        }

        if (string.IsNullOrEmpty(_adminKey))
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable);

        var supplied = context.HttpContext.Request.Headers["X-Admin-Key"];
        if (supplied.Count != 1 || string.IsNullOrEmpty(supplied[0]) ||
            !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(supplied[0]!)),
                SHA256.HashData(Encoding.UTF8.GetBytes(_adminKey))))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized);
        }

        return await next(context);
    }
}
