using OpenInform.Server.Ssh;

namespace OpenInform.Server.Services.SshCredentials;

public sealed record SshHostKeyObservationResponse(string Algorithm, string Fingerprint);

public sealed record CreateSshCredentialRequest(
    string Username,
    string HostKeyAlgorithm,
    string HostKeySha256Fingerprint,
    string BootstrapPassword);

public sealed record SshCredentialStatus(
    string Username,
    string PublicKey,
    string HostKeyAlgorithm,
    string HostKeySha256Fingerprint,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? LastUsedAt,
    DateTime? RotatedAt,
    DateTime? RevokedAt,
    bool Active);

public sealed class SshCredentialException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

internal static class DeviceMac
{
    public static string Normalize(string mac)
    {
        var normalized = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (normalized.Length != 12)
        {
            throw new SshCredentialException("A valid device MAC address is required.", StatusCodes.Status400BadRequest);
        }

        return normalized;
    }
}
