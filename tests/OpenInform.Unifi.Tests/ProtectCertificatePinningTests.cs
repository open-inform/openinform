using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpenInform.Unifi.Protect;

namespace OpenInform.Unifi.Tests;

public sealed class ProtectCertificatePinningTests
{
    [Fact]
    public void BlankPin_UsesStandardCertificateValidation()
    {
        using var handler = ProtectCertificatePinning.CreateHttpMessageHandler("");

        Assert.Null(handler.ServerCertificateCustomValidationCallback);
    }

    [Fact]
    public void ExactValidCertificate_AcceptsSelfSignedNameMismatch()
    {
        using var certificate = CreateCertificate(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var handler = ProtectCertificatePinning.CreateHttpMessageHandler(Pin(certificate));

        Assert.True(InvokeValidation(handler, certificate));
    }

    [Fact]
    public void DifferentCertificate_IsRejected()
    {
        using var expected = CreateCertificate(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var actual = CreateCertificate(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var handler = ProtectCertificatePinning.CreateHttpMessageHandler(Pin(expected));

        Assert.False(InvokeValidation(handler, actual));
    }

    [Theory]
    [InlineData(-2, -1)]
    [InlineData(1, 2)]
    public void CertificateOutsideValidityPeriod_IsRejected(int notBeforeDays, int notAfterDays)
    {
        using var certificate = CreateCertificate(
            DateTimeOffset.UtcNow.AddDays(notBeforeDays), DateTimeOffset.UtcNow.AddDays(notAfterDays));
        using var handler = ProtectCertificatePinning.CreateHttpMessageHandler(Pin(certificate));

        Assert.False(InvokeValidation(handler, certificate));
    }

    [Theory]
    [InlineData("not-a-sha256-pin")]
    [InlineData("AA:BB")]
    public void Options_RejectMalformedPins(string pin)
    {
        var options = new ProtectCompanionOptions { PinnedCertificateSha256 = pin };

        Assert.Contains(options.Validate(), error => error.Contains("PinnedCertificateSha256"));
    }

    [Fact]
    public void Options_AcceptColonSeparatedPin()
    {
        var pin = string.Join(':', Enumerable.Range(0, 32).Select(_ => "AA"));
        var options = new ProtectCompanionOptions { PinnedCertificateSha256 = pin };

        Assert.Empty(options.Validate());
    }

    private static bool InvokeValidation(HttpClientHandler handler, X509Certificate2 certificate)
    {
        using var message = new HttpRequestMessage();
        using var chain = new X509Chain();
        return handler.ServerCertificateCustomValidationCallback!(
            message, certificate, chain,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch);
    }

    private static string Pin(X509Certificate2 certificate) =>
        string.Join(':', certificate.GetCertHash(HashAlgorithmName.SHA256).Select(value => value.ToString("X2")));

    private static X509Certificate2 CreateCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=unifi.local", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(notBefore, notAfter);
    }
}
