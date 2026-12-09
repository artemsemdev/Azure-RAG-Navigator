using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace RAGNavigator.Web.Agent;

internal sealed class ChatOwner(IDataProtectionProvider protection)
{
    private const string Cookie = "ragnavigator-chat";
    private readonly IDataProtector _session = protection.CreateProtector("RAGNavigator.ChatSession.v1");

    public string? Get(HttpContext context, bool useBearer)
    {
        if (useBearer)
        {
            var subject = context.User.FindFirst(ClaimTypes.NameIdentifier) ?? context.User.FindFirst("sub");
            if (context.User.Identity?.IsAuthenticated != true || subject is null)
                return null;
            return Hash($"bearer:{subject.Issuer}:{subject.Value}");
        }

        if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address))
            return null;
        if (context.Request.Cookies.TryGetValue(Cookie, out var value))
        {
            try
            {
                return Hash(_session.Unprotect(value));
            }
            catch (CryptographicException)
            {
                // An invalid or expired key ring entry starts a fresh browser session.
            }
        }

        var session = $"local:{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}";
        context.Response.Cookies.Append(Cookie, _session.Protect(session), new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            MaxAge = TimeSpan.FromDays(30),
            Path = "/api"
        });
        return Hash(session);
    }

    private static string Hash(string owner) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(owner)));
}
