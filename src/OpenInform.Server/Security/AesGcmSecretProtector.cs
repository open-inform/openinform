using System.Security.Cryptography;
using System.Text;

namespace OpenInform.Server.Security;

public sealed class AesGcmSecretProtector : ISecretProtector
{
    private const int KeyLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int CommitmentLength = 32;
    private const int MaximumPlaintextLength = 64 * 1024;
    private const string EnvelopeVersion = "v1";

    private static readonly byte[] AssociatedData = "OpenInform.ISecretProtector.v1"u8.ToArray();
    private static readonly byte[] EncryptionContext = "OpenInform.encryption-key.v1"u8.ToArray();
    private static readonly byte[] CommitmentContext = "OpenInform.key-commitment.v1"u8.ToArray();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly byte[] _encryptionKey;
    private readonly byte[] _keyCommitment;

    private AesGcmSecretProtector(byte[] masterKey)
    {
        try
        {
            _encryptionKey = HMACSHA256.HashData(masterKey, EncryptionContext);
            _keyCommitment = HMACSHA256.HashData(masterKey, CommitmentContext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    public static AesGcmSecretProtector FromFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException("Ssh:MasterKeyPath must be an absolute path outside the database.");
        }

        return new AesGcmSecretProtector(LoadOrCreateKey(path));
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var plaintextBytes = StrictUtf8.GetBytes(plaintext);
        if (plaintextBytes.Length is 0 or > MaximumPlaintextLength)
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
            throw new ArgumentException("The protected value must contain between 1 and 65536 bytes.", nameof(plaintext));
        }

        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagLength];
        try
        {
            using (var aes = new AesGcm(_encryptionKey, TagLength))
            {
                aes.Encrypt(nonce, plaintextBytes, ciphertext, tag, AssociatedData);
            }

            return string.Join('.',
                EnvelopeVersion,
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(_keyCommitment),
                Convert.ToBase64String(tag),
                Convert.ToBase64String(ciphertext));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    public string Unprotect(string protectedText)
    {
        ArgumentNullException.ThrowIfNull(protectedText);
        var parts = protectedText.Split('.');
        if (parts.Length != 5 || parts[0] != EnvelopeVersion)
        {
            throw new CryptographicException("The protected value has an unsupported format or version.");
        }

        var nonce = DecodeCanonical(parts[1], NonceLength);
        var commitment = DecodeCanonical(parts[2], CommitmentLength);
        var tag = DecodeCanonical(parts[3], TagLength);
        var ciphertext = DecodeCanonical(parts[4], null);
        if (ciphertext.Length is 0 or > MaximumPlaintextLength ||
            !CryptographicOperations.FixedTimeEquals(commitment, _keyCommitment))
        {
            throw new CryptographicException("The protected value is not valid for this installation.");
        }

        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(_encryptionKey, TagLength);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);
            return StrictUtf8.GetString(plaintext);
        }
        catch (CryptographicException)
        {
            throw;
        }
        catch (DecoderFallbackException exception)
        {
            throw new CryptographicException("The protected value is not valid UTF-8.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(commitment);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(ciphertext);
        }
    }

    private static byte[] DecodeCanonical(string value, int? expectedLength)
    {
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(value);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("The protected value is not valid base64.", exception);
        }

        if (Convert.ToBase64String(decoded) != value || expectedLength is { } length && decoded.Length != length)
        {
            throw new CryptographicException("The protected value has a non-canonical or invalid field.");
        }

        return decoded;
    }

    private static byte[] LoadOrCreateKey(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
        {
            throw new InvalidOperationException("The directory containing Ssh:MasterKeyPath must already exist.");
        }

        if (File.Exists(path))
        {
            return ReadExistingKey(path);
        }

        var generated = RandomNumberGenerator.GetBytes(KeyLength);
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(path, options))
            {
                stream.Write(generated);
                stream.Flush(flushToDisk: true);
            }

            return generated;
        }
        catch (IOException) when (File.Exists(path))
        {
            CryptographicOperations.ZeroMemory(generated);
            return ReadExistingKey(path);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(generated);
            throw;
        }
    }

    private static byte[] ReadExistingKey(string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (true)
        {
            var info = new FileInfo(path);
            // Another initializer may expose the file before its contents are complete.
            if (info.LinkTarget is null && info.Length < KeyLength && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
                continue;
            }

            try
            {
                return ReadExistingKeyOnce(path);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
            }
        }
    }

    private static byte[] ReadExistingKeyOnce(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || info.Length != KeyLength)
        {
            throw new InvalidOperationException("The SSH master key must be a regular file containing exactly 32 bytes.");
        }

        if (!OperatingSystem.IsWindows() &&
            File.GetUnixFileMode(path) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
        {
            throw new InvalidOperationException("The SSH master key must be readable and writable only by its owner.");
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var key = new byte[KeyLength];
        stream.ReadExactly(key);
        if (stream.ReadByte() != -1)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidOperationException("The SSH master key must contain exactly 32 bytes.");
        }

        return key;
    }
}
