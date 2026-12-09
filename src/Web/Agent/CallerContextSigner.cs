using System.Security.Claims;
using System.Security.Cryptography;
using RAGNavigator.Contracts;

namespace RAGNavigator.Web.Agent;

internal sealed class CallerContextSigner(IConfiguration settings, IHttpContextAccessor accessor)
{
    internal string? ForOwner(string owner)
    {
        if (settings["Security:CallerContextPrivateKey"] is not { Length: > 0 } key)
            return null;
        var principal = accessor.HttpContext?.User;
        var roles = Claims(principal, ClaimTypes.Role).Concat(Claims(principal, "roles"))
            .Distinct(StringComparer.Ordinal).Take(32).ToArray();
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(key), out _);
        return SignedCallerContext.Sign(ecdsa, owner, roles, Claims(principal, "groups").Take(32).ToArray(), DateTimeOffset.UtcNow);
    }

    private static IEnumerable<string> Claims(ClaimsPrincipal? principal, string type) =>
        principal?.Identity?.IsAuthenticated == true
            ? principal.FindAll(type).Select(claim => claim.Value).Where(value => value.Length is > 0 and <= 64)
            : [];
}
