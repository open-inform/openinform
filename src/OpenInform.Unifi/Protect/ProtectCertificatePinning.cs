using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OpenInform.Unifi.Protect;

public static class ProtectCertificatePinning
{
    internal const string InvalidPinMessage =
        "PinnedCertificateSha256 must contain exactly 64 hexadecimal characters, with optional colons.";

    public static HttpClientHandler CreateHttpMessageHandler(string? pinnedCertificateSha256)
    {
        var handler = new HttpClientHandler();
        if (string.IsNullOrWhiteSpace(pinnedCertificateSha256))
            return handler;

        if (!TryNormalize(pinnedCertificateSha256, out var expectedHash))
            throw new InvalidOperationException(InvalidPinMessage);

        // An exact certificate pin replaces CA and hostname checks for a self-signed endpoint.
        handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            IsValidPinnedCertificate(certificate, expectedHash!);
        return handler;
    }

    internal static bool TryNormalize(string? value, out byte[]? hash)
    {
        hash = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var normalized = value.Trim().Replace(":", "");
        if (normalized.Length != 64 || normalized.Any(character => !Uri.IsHexDigit(character)))
            return false;

        hash = Convert.FromHexString(normalized);
        return true;
    }

    private static bool IsValidPinnedCertificate(
        X509Certificate2? certificate,
        byte[] expectedHash)
    {
        if (certificate is null)
            return false;

        var now = DateTime.UtcNow;
        return now >= certificate.NotBefore.ToUniversalTime() &&
            now <= certificate.NotAfter.ToUniversalTime() &&
            CryptographicOperations.FixedTimeEquals(
                certificate.GetCertHash(HashAlgorithmName.SHA256), expectedHash);
    }
}
