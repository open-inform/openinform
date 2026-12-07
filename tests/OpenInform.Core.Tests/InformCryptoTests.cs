using System.Security.Cryptography;
using System.Text;
using OpenInform.Core.Inform;

namespace OpenInform.Core.Tests;

/// <summary>
/// AES-128 authkey crypto per docs/protocol/04-encryption.md. The
/// known-answer tests encrypt with System.Security.Cryptography directly
/// (not the library under test) so they pin wire compatibility rather than
/// self-consistency.
/// </summary>
public class InformCryptoTests
{
    private static readonly byte[] DefaultKey = Convert.FromHexString("ba86f2bbe107c7c57eb5f2690775c712");
    private static readonly byte[] Iv =
    [
        0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07,
        0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F,
    ];
    private static readonly byte[] JsonPayload =
        Encoding.UTF8.GetBytes("""{"_type":"inform","mac":"001122334455","cfgversion":"0123456789abcdef"}""");

    // --- key material ---

    [Fact]
    public void ParseAuthKey_DefaultAuthKey_HexDecodesTo16RawBytes()
    {
        byte[] key = InformCrypto.ParseAuthKey(InformCrypto.DefaultAuthKey);
        Assert.Equal(16, key.Length);
        Assert.Equal(DefaultKey, key);
        Assert.Equal(DefaultKey, InformCrypto.DefaultKeyBytes);
    }

    [Fact]
    public void ParseAuthKey_WrongLength_Throws()
    {
        Assert.Throws<ArgumentException>(() => InformCrypto.ParseAuthKey("abcd"));
    }

    [Fact]
    public void ParseAuthKey_NonHex_Throws()
    {
        Assert.Throws<ArgumentException>(() => InformCrypto.ParseAuthKey("zz86f2bbe107c7c57eb5f2690775c712"));
    }

    [Fact]
    public void GenerateAuthKey_Produces32LowercaseHexChars()
    {
        string key = InformCrypto.GenerateAuthKey();
        Assert.Equal(32, key.Length);
        Assert.Equal(key, key.ToLowerInvariant());
        Assert.Equal(16, Convert.FromHexString(key).Length); // round-trips as hex
        Assert.NotEqual(key, InformCrypto.GenerateAuthKey());
    }

    // --- CBC ---

    [Fact]
    public void Cbc_EncryptDecrypt_RoundTrips()
    {
        byte[] ciphertext = InformCrypto.EncryptCbc(DefaultKey, Iv, JsonPayload);
        Assert.NotEqual(JsonPayload, ciphertext);
        Assert.Equal(0, ciphertext.Length % 16); // PKCS7 padded to the block size

        byte[] recovered = InformCrypto.DecryptCbc(DefaultKey, Iv, ciphertext);
        Assert.Equal(JsonPayload, recovered);
    }

    [Fact]
    public void Cbc_KnownAnswer_LibraryEncryptMatchesIndependentBclEncrypt()
    {
        // Independent encryption using the BCL directly, no library code.
        byte[] independent;
        using (var aes = Aes.Create())
        {
            aes.Key = DefaultKey;
            aes.IV = Iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var encryptor = aes.CreateEncryptor();
            independent = encryptor.TransformFinalBlock(JsonPayload, 0, JsonPayload.Length);
        }

        // Both directions pinned against the independent value.
        Assert.Equal(independent, InformCrypto.EncryptCbc(DefaultKey, Iv, JsonPayload));
        Assert.Equal(JsonPayload, InformCrypto.DecryptCbc(DefaultKey, Iv, independent));
    }

    [Fact]
    public void Cbc_WrongKey_FailsOrYieldsGarbage_NeverThePlaintext()
    {
        byte[] ciphertext = InformCrypto.EncryptCbc(DefaultKey, Iv, JsonPayload);
        byte[] wrongKey = RandomNumberGenerator.GetBytes(16);

        // The NoPadding fallback means a wrong key is not guaranteed to throw;
        // what must never happen is recovering the real plaintext.
        try
        {
            byte[] recovered = InformCrypto.DecryptCbc(wrongKey, Iv, ciphertext);
            Assert.NotEqual(JsonPayload, recovered);
        }
        catch (CryptographicException)
        {
            // Padding rejected the garbage: also acceptable.
        }
    }

    [Fact]
    public void Cbc_TruncatedCiphertext_Throws()
    {
        byte[] ciphertext = InformCrypto.EncryptCbc(DefaultKey, Iv, JsonPayload);
        Assert.Throws<CryptographicException>(
            () => InformCrypto.DecryptCbc(DefaultKey, Iv, ciphertext.AsSpan(0, ciphertext.Length - 3)));
    }

    // --- GCM ---
    // Src bug: InformCrypto.EncryptGcm/DecryptGcm (InformCrypto.cs:107,93) pass
    // the 16-byte header IV straight to System.Security.Cryptography.AesGcm,
    [Fact]
    public void Gcm_EncryptDecrypt_RoundTrips()
    {
        byte[] aad = new byte[InformEnvelope.HeaderLength];
        RandomNumberGenerator.Fill(aad);

        byte[] ciphertextAndTag = InformCrypto.EncryptGcm(DefaultKey, Iv, aad, JsonPayload);
        Assert.Equal(JsonPayload.Length + 16, ciphertextAndTag.Length); // 128-bit tag appended

        byte[] recovered = InformCrypto.DecryptGcm(DefaultKey, Iv, aad, ciphertextAndTag);
        Assert.Equal(JsonPayload, recovered);
    }

    [Fact]
    public void Gcm_KnownAnswer_LibraryEncryptMatchesIndependentBclEncrypt()
    {
        byte[] aad = new byte[InformEnvelope.HeaderLength];
        for (int i = 0; i < aad.Length; i++)
            aad[i] = (byte)(i * 7);

        // Independent encryption via BouncyCastle directly, no library code
        // (BCL AesGcm rejects the 16-byte nonce).
        var cipher = new Org.BouncyCastle.Crypto.Modes.GcmBlockCipher(new Org.BouncyCastle.Crypto.Engines.AesEngine());
        cipher.Init(true, new Org.BouncyCastle.Crypto.Parameters.AeadParameters(
            new Org.BouncyCastle.Crypto.Parameters.KeyParameter(DefaultKey), 128, Iv, aad));
        var independent = new byte[cipher.GetOutputSize(JsonPayload.Length)];
        var len = cipher.ProcessBytes(JsonPayload, 0, JsonPayload.Length, independent, 0);
        cipher.DoFinal(independent, len);

        Assert.Equal(independent, InformCrypto.EncryptGcm(DefaultKey, Iv, aad, JsonPayload));
        Assert.Equal(JsonPayload, InformCrypto.DecryptGcm(DefaultKey, Iv, aad, independent));
    }

    [Fact]
    public void Gcm_TamperedHeaderByte_FailsDecryption_HeaderIsAad()
    {
        // Build a full GCM inform via the library response path, then flip one
        // byte of the 40-byte header. The header is the AAD, so the tag check
        // must fail even though ciphertext and tag are untouched.
        var request = new InformEnvelope
        {
            HwAddr = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55],
            Flags = InformFlags.Encrypted | InformFlags.AesGcm,
            Iv = Iv,
        };
        var response = InformCrypto.EncryptForResponse(request, DefaultKey, JsonPayload);
        byte[] wire = response.Serialize();

        // Sanity: untampered decrypts fine.
        var ok = InformEnvelope.Parse(wire);
        Assert.Equal(JsonPayload, InformCrypto.DecryptPayload(ok, DefaultKey));

        wire[8] ^= 0xFF; // one hwaddr byte: header changes, flags/iv/datalen intact
        var tampered = InformEnvelope.Parse(wire);
        // GCM tag failure is mapped to the 400 protocol error, same as CBC.
        Assert.Throws<InformProtocolException>(() => InformCrypto.DecryptPayload(tampered, DefaultKey));
    }

    [Fact]
    public void Gcm_TamperedTag_FailsDecryption()
    {
        byte[] aad = new byte[InformEnvelope.HeaderLength];
        byte[] ciphertextAndTag = InformCrypto.EncryptGcm(DefaultKey, Iv, aad, JsonPayload);
        ciphertextAndTag[^1] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(
            () => InformCrypto.DecryptGcm(DefaultKey, Iv, aad, ciphertextAndTag));
    }

    [Fact]
    public void Gcm_PayloadShorterThanTag_Throws()
    {
        Assert.Throws<CryptographicException>(
            () => InformCrypto.DecryptGcm(DefaultKey, Iv, new byte[40], new byte[10]));
    }

    // --- DecryptPayload flag/policy handling ---

    [Fact]
    public void DecryptPayload_UnencryptedEnvelope_Rejected()
    {
        var envelope = new InformEnvelope
        {
            HwAddr = new byte[6],
            Iv = Iv,
            Flags = InformFlags.None,
            Payload = JsonPayload,
        };

        var ex = Assert.Throws<InformProtocolException>(() => InformCrypto.DecryptPayload(envelope, DefaultKey));
        Assert.Equal("Unencrypted payload is not allowed", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void DecryptPayload_CbcInformWithGcmOnlyPolicy_RejectedAsDowngrade()
    {
        var envelope = new InformEnvelope
        {
            HwAddr = new byte[6],
            Iv = Iv,
            Flags = InformFlags.Encrypted, // CBC
            Payload = InformCrypto.EncryptCbc(DefaultKey, Iv, JsonPayload),
        };

        var ex = Assert.Throws<InformProtocolException>(
            () => InformCrypto.DecryptPayload(envelope, DefaultKey, aesGcmOnly: true));
        Assert.Contains("downgrade", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void DecryptPayload_UndecryptableCbcInform_Throws400Equivalent()
    {
        // Payload length not a multiple of the block size fails under both
        // PKCS7 and the NoPadding fallback -> "unable to decrypt" -> HTTP 400.
        var envelope = new InformEnvelope
        {
            HwAddr = new byte[6],
            Iv = Iv,
            Flags = InformFlags.Encrypted,
            Payload = RandomNumberGenerator.GetBytes(10),
        };

        var ex = Assert.Throws<InformProtocolException>(() => InformCrypto.DecryptPayload(envelope, DefaultKey));
        Assert.Equal("Unable to decrypt inform", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    // --- response path (doc 03: flags 9 for GCM requests, 1 for CBC) ---

    [Fact]
    public void EncryptForResponse_CbcRequest_Flags1_FreshIv_SameKey()
    {
        var request = new InformEnvelope
        {
            HwAddr = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55],
            Flags = InformFlags.Encrypted,
            Iv = Iv,
        };

        var response = InformCrypto.EncryptForResponse(request, DefaultKey, JsonPayload);

        Assert.Equal(InformFlags.Encrypted, response.Flags);
        Assert.False(response.IsGcm);
        Assert.Equal(16, response.Iv.Length);
        Assert.NotEqual(Iv, response.Iv); // fresh IV per response
        Assert.Equal(request.HwAddr, response.HwAddr);

        var parsed = InformEnvelope.Parse(response.Serialize());
        Assert.Equal(JsonPayload, InformCrypto.DecryptPayload(parsed, DefaultKey));
    }

    [Fact]
    public void EncryptForResponse_GcmRequest_Flags9_TagIncludedInDataLen()
    {
        var request = new InformEnvelope
        {
            HwAddr = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55],
            Flags = InformFlags.Encrypted | InformFlags.AesGcm,
            Iv = Iv,
        };

        var response = InformCrypto.EncryptForResponse(request, DefaultKey, JsonPayload);

        Assert.Equal(InformFlags.Encrypted | InformFlags.AesGcm, response.Flags);
        Assert.Equal(JsonPayload.Length + 16, response.DataLength); // ciphertext + 128-bit tag

        var parsed = InformEnvelope.Parse(response.Serialize());
        Assert.Equal(JsonPayload, InformCrypto.DecryptPayload(parsed, DefaultKey));
    }
}
