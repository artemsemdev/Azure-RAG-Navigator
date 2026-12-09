using System.Security.Cryptography;
using RAGNavigator.Contracts;
using Xunit;

namespace RAGNavigator.Tests;

public sealed class SignedCallerContextTests
{
    [Fact]
    public void CallerContextRequiresTheTrustedKeyAndAValidLifetime()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key.ExportSubjectPublicKeyInfo(), out _);
        using var unrelated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var subject = new string('a', 64);
        var signed = SignedCallerContext.Sign(key, subject, ["Reader"], ["/engineering"], now);

        var caller = Assert.IsType<CallerContext>(SignedCallerContext.Validate(verifier, signed, now));
        Assert.Equal(subject, caller.Subject);
        Assert.Equal(["Reader"], caller.Roles);
        Assert.Equal(["/engineering"], caller.Groups);
        Assert.Null(SignedCallerContext.Validate(unrelated, signed, now));
        Assert.Null(SignedCallerContext.Validate(verifier, signed, now.AddMinutes(2)));
    }
}
