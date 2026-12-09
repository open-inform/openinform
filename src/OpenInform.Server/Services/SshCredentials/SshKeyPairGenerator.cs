using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Renci.SshNet;

namespace OpenInform.Server.Services.SshCredentials;

internal sealed record GeneratedSshKeyPair(string PrivateKeyOpenSsh, string PublicKeyOpenSsh);

internal static class SshKeyPairGenerator
{
    private const string Algorithm = "ssh-ed25519";
    private const string Comment = "openinform";
    private static readonly byte[] Magic = "openssh-key-v1\0"u8.ToArray();

    public static GeneratedSshKeyPair Generate()
    {
        var privateKey = new Ed25519PrivateKeyParameters(new SecureRandom());
        var publicKey = privateKey.GeneratePublicKey();
        var seed = privateKey.GetEncoded();
        var publicBytes = publicKey.GetEncoded();
        var publicBlob = BuildPublicBlob(publicBytes);
        var publicText = $"{Algorithm} {Convert.ToBase64String(publicBlob)} {Comment}";
        var privateText = BuildPrivateKey(seed, publicBytes, publicBlob);

        try
        {
            using var stream = new MemoryStream(Encoding.ASCII.GetBytes(privateText), writable: false);
            using var parsed = new PrivateKeyFile(stream);
        }
        catch (Exception exception)
        {
            throw new CryptographicException("Generated Ed25519 key validation failed.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }

        return new GeneratedSshKeyPair(privateText, publicText);
    }

    private static byte[] BuildPublicBlob(byte[] publicBytes)
    {
        using var stream = new MemoryStream();
        WriteString(stream, Encoding.ASCII.GetBytes(Algorithm));
        WriteString(stream, publicBytes);
        return stream.ToArray();
    }

    private static string BuildPrivateKey(byte[] seed, byte[] publicBytes, byte[] publicBlob)
    {
        using var privateSection = new MemoryStream();
        var check = (uint)RandomNumberGenerator.GetInt32(int.MaxValue);
        WriteUInt32(privateSection, check);
        WriteUInt32(privateSection, check);
        WriteString(privateSection, Encoding.ASCII.GetBytes(Algorithm));
        WriteString(privateSection, publicBytes);
        var privateBytes = new byte[64];
        seed.CopyTo(privateBytes, 0);
        publicBytes.CopyTo(privateBytes, 32);
        WriteString(privateSection, privateBytes);
        CryptographicOperations.ZeroMemory(privateBytes);
        WriteString(privateSection, Encoding.ASCII.GetBytes(Comment));
        var padding = 1;
        while (privateSection.Length % 8 != 0)
        {
            privateSection.WriteByte((byte)padding++);
        }

        using var envelope = new MemoryStream();
        envelope.Write(Magic);
        WriteString(envelope, "none"u8);
        WriteString(envelope, "none"u8);
        WriteString(envelope, ReadOnlySpan<byte>.Empty);
        WriteUInt32(envelope, 1);
        WriteString(envelope, publicBlob);
        WriteString(envelope, privateSection.ToArray());

        var encoded = Convert.ToBase64String(envelope.ToArray());
        var builder = new StringBuilder("-----BEGIN OPENSSH PRIVATE KEY-----\n");
        for (var offset = 0; offset < encoded.Length; offset += 70)
        {
            builder.Append(encoded, offset, Math.Min(70, encoded.Length - offset)).Append('\n');
        }

        return builder.Append("-----END OPENSSH PRIVATE KEY-----\n").ToString();
    }

    private static void WriteString(Stream stream, ReadOnlySpan<byte> value)
    {
        WriteUInt32(stream, checked((uint)value.Length));
        stream.Write(value);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
}
