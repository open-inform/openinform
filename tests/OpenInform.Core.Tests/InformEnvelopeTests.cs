using System.Buffers.Binary;
using OpenInform.Core.Inform;

namespace OpenInform.Core.Tests;

/// <summary>
/// Header round-trip byte-exactness and malformed-input rejection, per the
/// byte table and validation order in docs/protocol/03-inform-envelope.md.
/// </summary>
public class InformEnvelopeTests
{
    private static readonly byte[] Mac = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55];
    private static readonly byte[] Iv =
    [
        0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7,
        0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF,
    ];
    private static readonly byte[] Payload = [0xDE, 0xAD, 0xBE, 0xEF];

    private static InformEnvelope BuildKnownEnvelope()
    {
        return new InformEnvelope
        {
            HwAddr = Mac,
            Flags = InformFlags.Encrypted | InformFlags.AesGcm, // 0x0009
            Iv = Iv,
            DataVersion = 1,
            Payload = Payload,
        };
    }

    [Fact]
    public void Serialize_KnownFields_ProducesExactWireBytes()
    {
        var envelope = BuildKnownEnvelope();

        byte[] message = envelope.Serialize();

        // Full 40-byte header + 4-byte payload, per the doc 03 byte table.
        byte[] expected =
        [
            0x54, 0x4E, 0x42, 0x55, // offset 0: magic "TNBU"
            0x00, 0x00, 0x00, 0x01, // offset 4: version 1
            0x00, 0x11, 0x22, 0x33, 0x44, 0x55, // offset 8: hwaddr
            0x00, 0x09, // offset 14: flags (encrypted + AES-GCM)
            0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, // offset 16: IV
            0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF,
            0x00, 0x00, 0x00, 0x01, // offset 32: dataversion 1
            0x00, 0x00, 0x00, 0x04, // offset 36: datalen 4
            0xDE, 0xAD, 0xBE, 0xEF, // offset 40: payload
        ];
        Assert.Equal(expected, message);
    }

    [Fact]
    public void Serialize_WritesEveryFieldAtDocumentedOffset()
    {
        byte[] header = BuildKnownEnvelope().SerializeHeader();

        Assert.Equal(40, header.Length);
        Assert.Equal(0x544E4255u, BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4)));
        Assert.Equal(Mac, header.AsSpan(8, 6).ToArray());
        Assert.Equal(0x0009, BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(14)));
        Assert.Equal(Iv, header.AsSpan(16, 16).ToArray());
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(32)));
        Assert.Equal(4, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(36)));
    }

    [Fact]
    public void Parse_SerializeOutput_RoundTripsEveryField()
    {
        var original = BuildKnownEnvelope();

        var parsed = InformEnvelope.Parse(original.Serialize());

        Assert.Equal(Mac, parsed.HwAddr);
        Assert.Equal(InformFlags.Encrypted | InformFlags.AesGcm, parsed.Flags);
        Assert.Equal(Iv, parsed.Iv);
        Assert.Equal(1, parsed.DataVersion);
        Assert.Equal(Payload, parsed.Payload);
        Assert.Equal(4, parsed.DataLength);
        Assert.True(parsed.IsEncrypted);
        Assert.True(parsed.IsGcm);
        Assert.False(parsed.IsZlibCompressed);
        Assert.False(parsed.IsSnappyCompressed);
        // Re-serializing the parsed envelope is byte-identical.
        Assert.Equal(original.Serialize(), parsed.Serialize());
    }

    [Fact]
    public void Parse_MessageShorterThanMinContentLength_Throws()
    {
        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(new byte[7]));
        Assert.Equal("Content too short", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_MessageLongerThanMaxInformSize_Throws()
    {
        var message = new byte[InformEnvelope.MaxInformSize + 1];
        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(message));
        Assert.Equal("Content too long", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_BadMagic_Throws()
    {
        byte[] message = BuildKnownEnvelope().Serialize();
        message[0] = 0x00; // corrupt "TNBU"

        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(message));
        Assert.Equal("Bad packet magic", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_UnsupportedProtocolVersion_Throws()
    {
        byte[] message = BuildKnownEnvelope().Serialize();
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4), 2);

        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(message));
        Assert.Equal("Data version 2 is not supported", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_RealEsp32WireHeader_Parses()
    {
        // Captured from a factory USW-Flex-2.5G-8 (fw 2.1.5.958, ESP32):
        // "TNBU" magic, protocol version 0, flags 0x0003, data version 1.
        var header = Convert.FromHexString(
            "544e425500000000942a6f100008000383b026e108604e9cedfd29bf140571d000000001000006d0");
        var message = new byte[header.Length + 0x06d0]; // real data length from the capture
        header.CopyTo(message, 0);

        var envelope = InformEnvelope.Parse(message);

        Assert.Equal(InformFlags.Encrypted | InformFlags.CompressedZlib, envelope.Flags);
        Assert.Equal("942a6f100008", Convert.ToHexString(envelope.HwAddr).ToLowerInvariant());
        Assert.Equal(0x06d0, envelope.Payload.Length);
    }

    [Fact]
    public void Parse_ValidMagicAndVersionButShortHeader_Throws()
    {
        // 20 bytes: long enough for magic + version, too short for the header.
        var message = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(message, 0x544E4255);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4), 1);

        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(message));
        Assert.Equal("Header is too short", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_DataLenExceedsAvailablePayload_Throws()
    {
        byte[] message = BuildKnownEnvelope().Serialize();
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(36), 100); // only 4 bytes follow

        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(message));
        Assert.Equal("Bad data length", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_NegativeDataLen_Throws()
    {
        byte[] message = BuildKnownEnvelope().Serialize();
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(36), -1);

        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(message));
        Assert.Equal("Bad data length", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_UnsupportedDataVersion_Throws()
    {
        byte[] message = BuildKnownEnvelope().Serialize();
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(32), 7);

        var ex = Assert.Throws<InformProtocolException>(() => InformEnvelope.Parse(message));
        Assert.Equal("Data version 7 is not supported", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Parse_DataLenSmallerThanMessage_ParsesOnlyDataLenBytes()
    {
        // The doc bounds datalen at <= total - 40, not == total - 40.
        byte[] message = BuildKnownEnvelope().Serialize();
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(36), 2);

        var parsed = InformEnvelope.Parse(message);
        Assert.Equal(2, parsed.DataLength);
        Assert.Equal(Payload.AsSpan(0, 2).ToArray(), parsed.Payload);
    }
}
