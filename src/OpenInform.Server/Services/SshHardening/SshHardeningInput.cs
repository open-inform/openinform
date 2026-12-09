using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OpenInform.Server.Services.SshHardening;

public static class SshHardeningInput
{
    public const int MaximumPublicKeyLength = 2048;
    public const int MaximumPasswordLength = 1024;

    public static string NormalizePublicKey(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumPublicKeyLength ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new SshHardeningRequestException($"{fieldName} must be a trimmed SSH Ed25519 public key.", 400);
        }

        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 3 || parts[0] != "ssh-ed25519" ||
            (parts.Length == 3 && (parts[2].Length > 128 || parts[2].Any(char.IsControl))))
        {
            throw new SshHardeningRequestException($"{fieldName} must be an SSH Ed25519 public key.", 400);
        }

        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(parts[1]);
        }
        catch (FormatException)
        {
            throw new SshHardeningRequestException($"{fieldName} has invalid public-key encoding.", 400);
        }

        if (Convert.ToBase64String(blob) != parts[1] || !IsEd25519Blob(blob))
        {
            throw new SshHardeningRequestException($"{fieldName} has an invalid Ed25519 public-key payload.", 400);
        }

        return $"ssh-ed25519 {parts[1]}";
    }

    public static string NormalizeControllerCidr(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new SshHardeningRequestException("controllerCidr must be a canonical controller IP network.", 400);
        }

        var parts = value.Split('/');
        if (parts.Length != 2 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) ||
            !IPAddress.TryParse(parts[0], out var address))
        {
            throw new SshHardeningRequestException("controllerCidr must contain an IP address and prefix length.", 400);
        }

        var maximumPrefix = address.AddressFamily == AddressFamily.InterNetwork ? 32 :
            address.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : -1;
        if (prefix <= 0 || prefix > maximumPrefix || IPAddress.IsLoopback(address) ||
            address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv6Multicast) ||
            (address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes()[0] >= 224))
        {
            throw new SshHardeningRequestException("controllerCidr must be a non-loopback unicast network with a nonzero prefix.", 400);
        }

        var bytes = address.GetAddressBytes();
        var remainingBits = prefix;
        for (var index = 0; index < bytes.Length; index++)
        {
            var mask = remainingBits >= 8 ? byte.MaxValue :
                remainingBits <= 0 ? (byte)0 : (byte)(byte.MaxValue << (8 - remainingBits));
            if ((bytes[index] & ~mask) != 0)
            {
                throw new SshHardeningRequestException("controllerCidr must use the network address, not a host address.", 400);
            }

            bytes[index] &= mask;
            remainingBits -= 8;
        }

        return $"{new IPAddress(bytes)}/{prefix}";
    }

    private static bool IsEd25519Blob(byte[] blob)
    {
        const string algorithm = "ssh-ed25519";
        var expectedLength = 4 + algorithm.Length + 4 + 32;
        if (blob.Length != expectedLength || ReadLength(blob, 0) != algorithm.Length ||
            ReadLength(blob, 4 + algorithm.Length) != 32)
        {
            return false;
        }

        return Encoding.ASCII.GetString(blob, 4, algorithm.Length) == algorithm;
    }

    private static int ReadLength(byte[] blob, int offset) =>
        (blob[offset] << 24) | (blob[offset + 1] << 16) | (blob[offset + 2] << 8) | blob[offset + 3];
}
