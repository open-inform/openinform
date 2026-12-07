using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace OpenInform.Core.Inform;

/// <summary>
/// Authkey handling and AES-128 payload encryption for the inform protocol
/// (docs/protocol/04-encryption.md). An authkey is a 32-character hex
/// string; the AES-128 key is the 16 raw bytes obtained by hex-decoding it.
/// </summary>
public static class InformCrypto
{
    /// <summary>Factory authkey used by every unadopted device.</summary>
    public const string DefaultAuthKey = "ba86f2bbe107c7c57eb5f2690775c712";

    public const int AuthKeyHexLength = 32;
    public const int KeyLength = 16;
    public const int GcmTagLength = 16;

    private static readonly byte[] s_defaultKeyBytes = ParseAuthKey(DefaultAuthKey);

    /// <summary>The default authkey as 16 raw key bytes.</summary>
    public static byte[] DefaultKeyBytes => (byte[])s_defaultKeyBytes.Clone();

    /// <summary>Hex-decodes a 32-character authkey into 16 raw key bytes.</summary>
    public static byte[] ParseAuthKey(string authKey)
    {
        ArgumentNullException.ThrowIfNull(authKey);
        if (authKey.Length != AuthKeyHexLength)
            throw new ArgumentException($"authkey must be {AuthKeyHexLength} hex characters", nameof(authKey));

        try
        {
            return Convert.FromHexString(authKey);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("authkey must be valid hexadecimal", nameof(authKey), ex);
        }
    }

    /// <summary>Generates a new random authkey: 32 random hex chars = 16 random bytes.</summary>
    public static string GenerateAuthKey()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyLength)).ToLowerInvariant();
    }

    /// <summary>
    /// AES/CBC decrypt with PKCS5 padding, falling back to NoPadding on a
    /// padding failure (tolerance for firmwares that pad differently).
    /// </summary>
    public static byte[] DecryptCbc(byte[] key, byte[] iv, ReadOnlySpan<byte> ciphertext)
    {
        ValidateKeyAndIv(key, iv);
        try
        {
            return DecryptCbc(key, iv, ciphertext, PaddingMode.PKCS7);
        }
        catch (CryptographicException)
        {
            return DecryptCbc(key, iv, ciphertext, PaddingMode.None);
        }
    }

    /// <summary>AES/CBC encrypt with PKCS5 padding.</summary>
    public static byte[] EncryptCbc(byte[] key, byte[] iv, ReadOnlySpan<byte> plaintext)
    {
        ValidateKeyAndIv(key, iv);
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plaintext.ToArray(), 0, plaintext.Length);
    }

    /// <summary>
    /// AES/GCM decrypt. <paramref name="ciphertextAndTag"/> carries the 128-bit
    /// tag appended after the ciphertext, as on the wire. The AAD is the
    /// 40-byte inform header. The 16-byte header IV is legal per NIST (Java's
    /// AES/GCM/NoPadding accepts it) but BCL AesGcm takes only 12-byte nonces,
    /// so this goes through BouncyCastle's GcmBlockCipher.
    /// </summary>
    public static byte[] DecryptGcm(byte[] key, byte[] iv, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> ciphertextAndTag)
    {
        ValidateKeyAndIv(key, iv);
        if (ciphertextAndTag.Length < GcmTagLength)
            throw new CryptographicException("GCM payload is shorter than the tag");

        try
        {
            var cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(false, new AeadParameters(new KeyParameter(key), GcmTagLength * 8, iv, aad.ToArray()));
            var output = new byte[cipher.GetOutputSize(ciphertextAndTag.Length)];
            var len = cipher.ProcessBytes(ciphertextAndTag.ToArray(), 0, ciphertextAndTag.Length, output, 0);
            cipher.DoFinal(output, len);
            return output;
        }
        catch (Org.BouncyCastle.Crypto.InvalidCipherTextException ex)
        {
            throw new CryptographicException("GCM authentication failed", ex);
        }
    }

    /// <summary>
    /// AES/GCM encrypt; returns ciphertext with the 128-bit tag appended.
    /// The AAD is the 40-byte inform header.
    /// </summary>
    public static byte[] EncryptGcm(byte[] key, byte[] iv, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> plaintext)
    {
        ValidateKeyAndIv(key, iv);
        var cipher = new GcmBlockCipher(new AesEngine());
        cipher.Init(true, new AeadParameters(new KeyParameter(key), GcmTagLength * 8, iv, aad.ToArray()));
        var output = new byte[cipher.GetOutputSize(plaintext.Length)];
        var len = cipher.ProcessBytes(plaintext.ToArray(), 0, plaintext.Length, output, 0);
        cipher.DoFinal(output, len);
        return output;
    }

    /// <summary>
    /// Decrypts an envelope payload with the given key, selecting CBC or GCM
    /// from the header flags. When <paramref name="aesGcmOnly"/> is set, a CBC
    /// inform is rejected as a downgrade attempt.
    /// </summary>
    public static byte[] DecryptPayload(InformEnvelope envelope, byte[] key, bool aesGcmOnly = false)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!envelope.IsEncrypted)
            throw new InformProtocolException("Unencrypted payload is not allowed");

        if (envelope.IsGcm)
        {
            try
            {
                return DecryptGcm(key, envelope.Iv, envelope.SerializeHeader(), envelope.Payload);
            }
            catch (CryptographicException)
            {
                throw new InformProtocolException("Unable to decrypt inform");
            }
        }

        if (aesGcmOnly)
        {
            throw new InformProtocolException(
                "Device tried to downgrade inform encryption from AES-GCM to AES-CBC, rejecting inform");
        }

        try
        {
            return DecryptCbc(key, envelope.Iv, envelope.Payload);
        }
        catch (CryptographicException)
        {
            throw new InformProtocolException("Unable to decrypt inform");
        }
    }

    /// <summary>
    /// Builds the encrypted response to an inform request: fresh random IV,
    /// flags mirroring the request mode (9 = AES-GCM, 1 = AES-CBC), same key.
    /// Returns the envelope ready to serialize.
    /// </summary>
    public static InformEnvelope EncryptForResponse(InformEnvelope request, byte[] key, ReadOnlySpan<byte> plaintextJson)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateKeyAndIv(key, request.Iv);

        var response = new InformEnvelope
        {
            Version = request.Version, // devices ignore replies with another version; ESP32 sends 0
            HwAddr = request.HwAddr,
            Iv = RandomNumberGenerator.GetBytes(InformEnvelope.IvLength),
            Flags = request.IsGcm ? InformFlags.Encrypted | InformFlags.AesGcm : InformFlags.Encrypted,
            DataVersion = InformEnvelope.SupportedDataVersion,
        };

        if (response.IsGcm)
        {
            // GCM datalen covers ciphertext + 16-byte tag; the AAD is the
            // header with the final datalen, so serialize before encrypting.
            response.Payload = new byte[plaintextJson.Length + GcmTagLength];
            response.Payload = EncryptGcm(key, response.Iv, response.SerializeHeader(), plaintextJson);
        }
        else
        {
            response.Payload = EncryptCbc(key, response.Iv, plaintextJson);
        }

        return response;
    }

    private static byte[] DecryptCbc(byte[] key, byte[] iv, ReadOnlySpan<byte> ciphertext, PaddingMode padding)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = padding;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(ciphertext.ToArray(), 0, ciphertext.Length);
    }

    private static void ValidateKeyAndIv(byte[] key, byte[] iv)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(iv);
        if (key.Length != KeyLength)
            throw new ArgumentException($"key must be {KeyLength} bytes", nameof(key));
        if (iv.Length != InformEnvelope.IvLength)
            throw new ArgumentException($"iv must be {InformEnvelope.IvLength} bytes", nameof(iv));
    }
}
