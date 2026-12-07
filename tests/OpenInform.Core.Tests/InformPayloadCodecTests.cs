using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OpenInform.Core.Inform;

namespace OpenInform.Core.Tests;

/// <summary>
/// The decode pipeline of docs/protocol/03-inform-envelope.md
/// ("Payload processing": decrypt, then inflate, then JSON-parse). All
/// inbound messages are built with the BCL directly, never with library code.
/// </summary>
public class InformPayloadCodecTests
{
    private static readonly byte[] DefaultKey = Convert.FromHexString("ba86f2bbe107c7c57eb5f2690775c712");
    private static readonly byte[] Iv =
    [
        0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17,
        0x18, 0x19, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F,
    ];
    private static readonly byte[] Mac = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55];
    private const string InformJson =
        """{"_type":"inform","mac":"001122334455","ip":"198.51.100.34","cfgversion":"0123456789abcdef"}""";

    private static byte[] ZlibCompressIndependent(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }
        return output.ToArray();
    }

    private static byte[] CbcEncryptIndependent(byte[] plaintext)
    {
        using var aes = Aes.Create();
        aes.Key = DefaultKey;
        aes.IV = Iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plaintext, 0, plaintext.Length);
    }

    /// <summary>
    /// Builds a wire message: zlib-compressed, AES-CBC encrypted inform,
    /// flags 0x0003, entirely with BCL primitives.
    /// </summary>
    private static byte[] BuildZlibCbcWireMessage(byte[] json)
    {
        byte[] payload = CbcEncryptIndependent(ZlibCompressIndependent(json));
        var envelope = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted | InformFlags.CompressedZlib,
            Iv = Iv,
            Payload = payload,
        };
        return envelope.Serialize();
    }

    [Fact]
    public void Decode_ZlibCompressedCbcInform_RecoversOriginalJson()
    {
        byte[] wire = BuildZlibCbcWireMessage(Encoding.UTF8.GetBytes(InformJson));

        var envelope = InformEnvelope.Parse(wire);
        byte[] decoded = InformPayloadCodec.Decode(envelope, DefaultKey);

        Assert.Equal(InformJson, Encoding.UTF8.GetString(decoded));
    }

    [Fact]
    public void Decode_ZlibCompressedGcmInform_RecoversOriginalJson()
    {
        byte[] compressed = ZlibCompressIndependent(Encoding.UTF8.GetBytes(InformJson));

        // GCM binds the header (with the final datalen) as AAD, so the header
        // must exist before encrypting: reserve the payload length first.
        var envelope = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted | InformFlags.CompressedZlib | InformFlags.AesGcm,
            Iv = Iv,
            Payload = new byte[compressed.Length + 16],
        };
        byte[] header = envelope.SerializeHeader();

        // Independent GCM encryption via BouncyCastle (BCL AesGcm rejects the
        // 16-byte nonce); the library under test decrypts it.
        var cipher = new Org.BouncyCastle.Crypto.Modes.GcmBlockCipher(new Org.BouncyCastle.Crypto.Engines.AesEngine());
        cipher.Init(true, new Org.BouncyCastle.Crypto.Parameters.AeadParameters(
            new Org.BouncyCastle.Crypto.Parameters.KeyParameter(DefaultKey), 128, Iv, header));
        var payloadOut = new byte[cipher.GetOutputSize(compressed.Length)];
        var len = cipher.ProcessBytes(compressed, 0, compressed.Length, payloadOut, 0);
        cipher.DoFinal(payloadOut, len);
        envelope.Payload = payloadOut;

        var parsed = InformEnvelope.Parse(envelope.Serialize());
        byte[] decoded = InformPayloadCodec.Decode(parsed, DefaultKey);

        Assert.Equal(InformJson, Encoding.UTF8.GetString(decoded));
    }

    [Fact]
    public void Decode_DecodedPayload_ParsesAsJson()
    {
        byte[] wire = BuildZlibCbcWireMessage(Encoding.UTF8.GetBytes(InformJson));
        var envelope = InformEnvelope.Parse(wire);
        byte[] decoded = InformPayloadCodec.Decode(envelope, DefaultKey);

        using var doc = InformPayloadCodec.ParseJson(decoded);
        Assert.Equal("inform", doc.RootElement.GetProperty("_type").GetString());
        Assert.Equal("001122334455", doc.RootElement.GetProperty("mac").GetString());
    }

    [Fact]
    public void ParseJson_Garbage_ThrowsInvalidJson400Equivalent()
    {
        var ex = Assert.Throws<InformProtocolException>(
            () => InformPayloadCodec.ParseJson([0x01, 0x02, 0x03]));
        Assert.Equal("invalid JSON", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Decode_WrongKey_YieldsGarbage_ThenJsonParseFails400()
    {
        // Doc 04: "All fail: log 'Unable to decrypt' and return HTTP 400".
        // With the CBC NoPadding fallback a wrong key decrypts to garbage and
        // surfaces as invalid JSON; either way the outcome is a 400.
        var envelope = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted,
            Iv = Iv,
            Payload = CbcEncryptIndependent(Encoding.UTF8.GetBytes(InformJson)),
        };
        byte[] wrongKey = RandomNumberGenerator.GetBytes(16);

        var ex = Assert.Throws<InformProtocolException>(() =>
        {
            byte[] decoded = InformPayloadCodec.Decode(envelope, wrongKey);
            InformPayloadCodec.ParseJson(decoded);
        });
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Decode_BothCompressionFlagsSet_Rejected()
    {
        var envelope = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted | InformFlags.CompressedZlib | InformFlags.CompressedSnappy,
            Iv = Iv,
            Payload = CbcEncryptIndependent(Encoding.UTF8.GetBytes(InformJson)),
        };

        var ex = Assert.Throws<InformProtocolException>(() => InformPayloadCodec.Decode(envelope, DefaultKey));
        Assert.Equal("Both zlib and snappy compression flags set", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Decode_UnencryptedInform_RejectedUnlessExplicitlyAllowed()
    {
        var envelope = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.None,
            Iv = Iv,
            Payload = Encoding.UTF8.GetBytes(InformJson),
        };

        var ex = Assert.Throws<InformProtocolException>(() => InformPayloadCodec.Decode(envelope, DefaultKey));
        Assert.Equal("Unencrypted payload is not allowed", ex.Message);
        Assert.Equal(400, ex.HttpStatus);

        byte[] allowed = InformPayloadCodec.Decode(envelope, DefaultKey, allowPlaintext: true);
        Assert.Equal(InformJson, Encoding.UTF8.GetString(allowed));
    }

    [Fact]
    public void Decode_DefaultKeyInform_ZlibDecompressionIsCappedAt10Mb()
    {
        // Anti-zip-bomb cap applies only when the default authkey was used.
        byte[] big = new byte[InformEnvelope.MaxInformSize + 1]; // highly compressible zeros
        byte[] payload = CbcEncryptIndependent(ZlibCompressIndependent(big));
        var envelope = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted | InformFlags.CompressedZlib,
            Iv = Iv,
            Payload = payload,
        };

        var ex = Assert.Throws<InformProtocolException>(() => InformPayloadCodec.Decode(envelope, DefaultKey));
        Assert.Contains("exceeds limit for default authkey", ex.Message);

        // A non-default (i.e. adopted-device) key is exempt from the cap.
        byte[] otherKey = RandomNumberGenerator.GetBytes(16);
        byte[] otherPayload;
        using (var aes = Aes.Create())
        {
            aes.Key = otherKey;
            aes.IV = Iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var encryptor = aes.CreateEncryptor();
            otherPayload = encryptor.TransformFinalBlock(ZlibCompressIndependent(big), 0, ZlibCompressIndependent(big).Length);
        }
        var otherEnvelope = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted | InformFlags.CompressedZlib,
            Iv = Iv,
            Payload = otherPayload,
        };
        Assert.Equal(big.Length, InformPayloadCodec.Decode(otherEnvelope, otherKey).Length);
    }

    // --- response path: encrypt per request flag combination (doc 03) ---

    [Fact]
    public void ResponsePath_CbcRequest_ProducesDecryptableCbcResponse()
    {
        var request = InformEnvelope.Parse(BuildZlibCbcWireMessage(Encoding.UTF8.GetBytes(InformJson)));
        byte[] responseJson = Encoding.UTF8.GetBytes("""{"_type":"noop","interval":10}""");

        var response = InformCrypto.EncryptForResponse(request, DefaultKey, responseJson);
        byte[] wire = response.Serialize();

        var parsed = InformEnvelope.Parse(wire);
        Assert.Equal(InformFlags.Encrypted, parsed.Flags); // 1: CBC, no compression
        byte[] decoded = InformPayloadCodec.Decode(parsed, DefaultKey);
        Assert.Equal("""{"_type":"noop","interval":10}""", Encoding.UTF8.GetString(decoded));
    }

    [Fact]
    public void ResponsePath_GcmRequest_ProducesDecryptableGcmResponse()
    {
        // EncryptForResponse only reads the request's hwaddr, IV and flags.
        var request = new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted | InformFlags.AesGcm,
            Iv = Iv,
        };
        byte[] responseJson = Encoding.UTF8.GetBytes("""{"_type":"setparam","cfgversion":"0123456789abcdef"}""");

        var response = InformCrypto.EncryptForResponse(request, DefaultKey, responseJson);

        var parsed = InformEnvelope.Parse(response.Serialize());
        Assert.Equal(InformFlags.Encrypted | InformFlags.AesGcm, parsed.Flags); // 9: GCM
        byte[] decoded = InformPayloadCodec.Decode(parsed, DefaultKey);
        Assert.Equal("""{"_type":"setparam","cfgversion":"0123456789abcdef"}""", Encoding.UTF8.GetString(decoded));
    }
}

public class Esp32WireCaptureTest
{
    [Fact]
    public void Decode_RealEsp32Inform_Succeeds()
    {
        var body = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "inform-esp32-usw-flex-2-5g-8.bin"));
        var envelope = OpenInform.Core.Inform.InformEnvelope.Parse(body);
        var json = System.Text.Encoding.UTF8.GetString(
            OpenInform.Core.Inform.InformPayloadCodec.Decode(envelope, OpenInform.Core.Inform.InformCrypto.DefaultKeyBytes));
        Assert.Contains("USW-Flex-2.5G-8", json);
    }

    [Fact]
    public void Decode_RealEsp32GcmInform_Succeeds()
    {
        // GCM inform from the same switch: flags 0x000B (GCM+zlib), protocol
        // version 0, factory authkey (the setparam was never applied).
        var key = OpenInform.Core.Inform.InformCrypto.DefaultKeyBytes;
        var body = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "inform-esp32-usw-flex-2-5g-8-gcm.bin"));
        var envelope = OpenInform.Core.Inform.InformEnvelope.Parse(body);
        var json = System.Text.Encoding.UTF8.GetString(
            OpenInform.Core.Inform.InformPayloadCodec.Decode(envelope, key));
        Assert.Contains("USM25G8", json);
    }
}
