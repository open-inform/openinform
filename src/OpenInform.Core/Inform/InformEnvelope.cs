using System.Buffers.Binary;

namespace OpenInform.Core.Inform;

/// <summary>
/// The UniFi inform envelope: a fixed 40-byte big-endian header followed by a
/// payload that is optionally AES-encrypted and optionally compressed.
/// Layout and validation order per docs/protocol/03-inform-envelope.md.
/// </summary>
public sealed class InformEnvelope
{
    public const uint MagicValue = 0x544E4255; // "TNBU" on the wire ("UBNT" little-endian)
    public const int ProtocolVersion = 1;
    public const int SupportedDataVersion = 1;
    public const int HeaderLength = 40;
    public const int MinContentLength = 8;
    public const int MaxInformSize = 10485760; // 10 MB

    public const int HwAddrOffset = 8;
    public const int HwAddrLength = 6;
    public const int FlagsOffset = 14;
    public const int IvOffset = 16;
    public const int IvLength = 16;
    public const int DataVersionOffset = 32;
    public const int DataLengthOffset = 36;

    private readonly byte[] _hwAddr = new byte[HwAddrLength];
    private readonly byte[] _iv = new byte[IvLength];
    private byte[] _payload = [];

    /// <summary>Device MAC (6 bytes), used for device lookup and authkey selection.</summary>
    public byte[] HwAddr
    {
        get => _hwAddr;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length != HwAddrLength)
                throw new ArgumentException($"hwaddr must be {HwAddrLength} bytes", nameof(value));
            value.CopyTo(_hwAddr, 0);
        }
    }

    public InformFlags Flags { get; set; }

    /// <summary>AES IV (16 bytes), random per message; responses get a fresh one.</summary>
    public byte[] Iv
    {
        get => _iv;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length != IvLength)
                throw new ArgumentException($"iv must be {IvLength} bytes", nameof(value));
            value.CopyTo(_iv, 0);
        }
    }

    /// <summary>Field at offset 32; must be 1.</summary>
    public int DataVersion { get; set; } = SupportedDataVersion;

    /// <summary>
    /// Protocol version from offset 4. ESP32 firmware sends 0; preserved on
    /// parse so a re-serialized header stays byte-identical (GCM AAD covers it).
    /// </summary>
    public int Version { get; set; } = ProtocolVersion;
    /// <summary>
    /// Payload as it appears on the wire (still encrypted/compressed).
    /// For GCM this includes the trailing 16-byte tag.
    /// </summary>
    public byte[] Payload
    {
        get => _payload;
        set => _payload = value ?? throw new ArgumentNullException(nameof(value));
    }

    public int DataLength => _payload.Length;

    public bool IsEncrypted => (Flags & InformFlags.Encrypted) != 0;
    public bool IsZlibCompressed => (Flags & InformFlags.CompressedZlib) != 0;
    public bool IsSnappyCompressed => (Flags & InformFlags.CompressedSnappy) != 0;
    public bool IsGcm => (Flags & InformFlags.AesGcm) != 0;

    /// <summary>
    /// Parses a full inform message (header + payload), validating in the
    /// documented order: content length, magic, version, header fields
    /// (datalen bounds), data version.
    /// </summary>
    public static InformEnvelope Parse(ReadOnlySpan<byte> message)
    {
        if (message.Length < MinContentLength)
            throw new InformProtocolException("Content too short");
        if (message.Length > MaxInformSize)
            throw new InformProtocolException("Content too long");

        uint magic = BinaryPrimitives.ReadUInt32BigEndian(message);
        if (magic != MagicValue)
            throw new InformProtocolException("Bad packet magic");

        int version = BinaryPrimitives.ReadInt32BigEndian(message.Slice(4));
        if (version is < 0 or > ProtocolVersion)
            throw new InformProtocolException($"Data version {version} is not supported");

        if (message.Length < HeaderLength)
            throw new InformProtocolException("Header is too short");

        var envelope = new InformEnvelope
        {
            Version = version,
            Flags = (InformFlags)BinaryPrimitives.ReadUInt16BigEndian(message.Slice(FlagsOffset)),
            DataVersion = BinaryPrimitives.ReadInt32BigEndian(message.Slice(DataVersionOffset)),
        };
        message.Slice(HwAddrOffset, HwAddrLength).CopyTo(envelope._hwAddr);
        message.Slice(IvOffset, IvLength).CopyTo(envelope._iv);

        int dataLength = BinaryPrimitives.ReadInt32BigEndian(message.Slice(DataLengthOffset));
        if (dataLength < 0 || dataLength > message.Length - HeaderLength)
            throw new InformProtocolException("Bad data length");

        if (envelope.DataVersion != SupportedDataVersion)
            throw new InformProtocolException($"Data version {envelope.DataVersion} is not supported");

        envelope.Payload = message.Slice(HeaderLength, dataLength).ToArray();
        return envelope;
    }

    /// <summary>Serializes the 40-byte header, big-endian.</summary>
    public byte[] SerializeHeader()
    {
        var header = new byte[HeaderLength];
        SerializeHeader(header);
        return header;
    }

    /// <summary>Writes the 40-byte header into <paramref name="destination"/>, big-endian.</summary>
    public void SerializeHeader(Span<byte> destination)
    {
        if (destination.Length < HeaderLength)
            throw new ArgumentException($"destination must be at least {HeaderLength} bytes", nameof(destination));

        BinaryPrimitives.WriteUInt32BigEndian(destination, MagicValue);
        BinaryPrimitives.WriteInt32BigEndian(destination.Slice(4), Version);
        _hwAddr.CopyTo(destination.Slice(HwAddrOffset));
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(FlagsOffset), (ushort)Flags);
        _iv.CopyTo(destination.Slice(IvOffset));
        BinaryPrimitives.WriteInt32BigEndian(destination.Slice(DataVersionOffset), DataVersion);
        BinaryPrimitives.WriteInt32BigEndian(destination.Slice(DataLengthOffset), DataLength);
    }

    /// <summary>Serializes header + payload as they appear on the wire.</summary>
    public byte[] Serialize()
    {
        var message = new byte[HeaderLength + _payload.Length];
        SerializeHeader(message);
        _payload.CopyTo(message, HeaderLength);
        return message;
    }
}
