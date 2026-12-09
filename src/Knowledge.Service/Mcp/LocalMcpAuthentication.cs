using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using RAGNavigator.Contracts;

namespace RAGNavigator.Knowledge.Service.Mcp;

internal sealed class LocalMcpAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string SchemeName = "McpBearer";
    private const int RequestLimitBytes = 16 * 1024;

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var secret = configuration["Security:McpBearerToken"];
        if (string.IsNullOrEmpty(secret) || Request.Headers.Authorization.Count != 1
            || !AuthenticationHeaderValue.TryParse(Request.Headers.Authorization[0], out var header)
            || !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter)
            || !CryptographicOperations.FixedTimeEquals(Hash(header.Parameter), Hash(secret)))
        {
            return Task.FromResult(AuthenticateResult.Fail("MCP bearer authentication failed."));
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "local-mcp")], Scheme.Name);
        if (Request.Headers.TryGetValue(SignedCallerContext.HeaderName, out var contexts))
        {
            if (contexts.Count != 1 || contexts[0] is not { } signed ||
                configuration["Security:CallerContextPublicKey"] is not { Length: > 0 } publicKey)
                return Task.FromResult(AuthenticateResult.Fail("Caller context is invalid."));

            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (SignedCallerContext.Validate(verifier, signed, DateTimeOffset.UtcNow) is not { } caller)
                return Task.FromResult(AuthenticateResult.Fail("Caller context is invalid."));

            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, caller.Subject));
            identity.AddClaims(caller.Roles.Select(role => new Claim(ClaimTypes.Role, role)));
            identity.AddClaims(caller.Groups.Select(group => new Claim("groups", group)));
        }

        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    internal static async Task LimitRequestAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.ContentLength > RequestLimitBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = RequestLimitBytes;

        try
        {
            await next(context);
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
        {
            context.Response.StatusCode = error.StatusCode;
        }
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
