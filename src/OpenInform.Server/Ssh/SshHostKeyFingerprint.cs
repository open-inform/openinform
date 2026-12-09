using System.Security.Cryptography;

namespace OpenInform.Server.Ssh;

public sealed class SshHostKeyFingerprint : IEquatable<SshHostKeyFingerprint>
{
    public const string Prefix = "SHA256:";

    private const int Sha256Length = 32;
    private readonly byte[] _bytes;

    private SshHostKeyFingerprint(byte[] bytes)
    {
        _bytes = bytes;
        Value = Prefix + Convert.ToBase64String(bytes).TrimEnd('=');
    }

    public string Value { get; }

    public static SshHostKeyFingerprint Parse(string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

        if (!fingerprint.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new FormatException("The SSH host-key fingerprint must use SHA-256.");
        }

        var encoded = fingerprint[Prefix.Length..];
        if (encoded.Length is not (43 or 44) ||
            !encoded.All(character =>
                character is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/' or '=') ||
            (encoded.Length == 43 && encoded.Contains('=')) ||
            (encoded.Length == 44 && !encoded.EndsWith('=')))
        {
            throw new FormatException("The SSH host-key fingerprint is not valid base64-encoded SHA-256.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(encoded.Length == 43 ? encoded + "=" : encoded);
        }
        catch (FormatException exception)
        {
            throw new FormatException("The SSH host-key fingerprint is not valid base64-encoded SHA-256.", exception);
        }

        if (bytes.Length != Sha256Length)
        {
            throw new FormatException("The SSH host-key fingerprint must contain exactly 32 bytes.");
        }

        return new SshHostKeyFingerprint(bytes);
    }

    public static SshHostKeyFingerprint FromPublicKey(ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.IsEmpty)
        {
            throw new ArgumentException("The SSH host public key cannot be empty.", nameof(publicKey));
        }

        return new SshHostKeyFingerprint(SHA256.HashData(publicKey));
    }

    public bool Matches(ReadOnlySpan<byte> publicKey) =>
        !publicKey.IsEmpty && CryptographicOperations.FixedTimeEquals(
            _bytes,
            SHA256.HashData(publicKey));

    public bool Equals(SshHostKeyFingerprint? other) =>
        other is not null && CryptographicOperations.FixedTimeEquals(_bytes, other._bytes);

    public override bool Equals(object? obj) => Equals(obj as SshHostKeyFingerprint);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    public override string ToString() => Value;
}
