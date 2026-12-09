using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RAGNavigator.Contracts;

public sealed record CallerContext(
    [property: JsonPropertyName("iss")] string Issuer,
    [property: JsonPropertyName("aud")] string Audience,
    [property: JsonPropertyName("sub")] string Subject,
    [property: JsonPropertyName("iat")] long IssuedAt,
    [property: JsonPropertyName("exp")] long ExpiresAt,
    string[] Roles,
    string[] Groups);

public static class SignedCallerContext
{
    public const string HeaderName = "X-Rag-Caller-Context";
    private const string Issuer = "rag-web";
    private const string Audience = "rag-agent";
    private const int LifetimeSeconds = 120;
    private static readonly string Header = Base64Url.EncodeToString("""{"alg":"ES256","typ":"ragnav-caller+jwt"}"""u8);

    public static string Sign(ECDsa key, string subject, string[] roles, string[] groups, DateTimeOffset now)
    {
        var issued = now.ToUnixTimeSeconds();
        var context = new CallerContext(Issuer, Audience, subject, issued, issued + LifetimeSeconds, roles, groups);
        var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(context, JsonSerializerOptions.Web));
        var input = $"{Header}.{payload}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{input}.{Base64Url.EncodeToString(signature)}";
    }

    public static CallerContext? Validate(ECDsa key, string token, DateTimeOffset now)
    {
        if (token.Length > 8192)
            return null;
        var parts = token.Split('.');
        if (parts.Length != 3 || !string.Equals(parts[0], Header, StringComparison.Ordinal))
            return null;
        try
        {
            var signed = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
            if (!key.VerifyData(signed, Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return null;
            var context = JsonSerializer.Deserialize<CallerContext>(Base64Url.DecodeFromChars(parts[1]), JsonSerializerOptions.Web);
            return IsValid(context, now.ToUnixTimeSeconds()) ? context : null;
        }
        catch (Exception error) when (error is JsonException or FormatException or CryptographicException)
        {
            return null;
        }
    }

    private static bool IsValid(CallerContext? context, long now)
    {
        if (context is not { Issuer: Issuer, Audience: Audience, Subject.Length: 64 })
            return false;
        if (context.IssuedAt < now - LifetimeSeconds || context.IssuedAt > now + 5)
            return false;
        if (context.ExpiresAt <= now || context.ExpiresAt != context.IssuedAt + LifetimeSeconds)
            return false;
        return context.Subject.All(character => char.IsAsciiHexDigitLower(character))
            && ValidValues(context.Roles) && ValidValues(context.Groups);
    }

    private static bool ValidValues(string[]? values) =>
        values is { Length: <= 32 } && values.All(value => value is { Length: > 0 and <= 64 });
}
