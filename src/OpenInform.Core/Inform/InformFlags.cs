namespace OpenInform.Core.Inform;

/// <summary>
/// 16-bit flag field at offset 14 of the inform header
/// (docs/protocol/03-inform-envelope.md).
/// </summary>
[Flags]
public enum InformFlags : ushort
{
    None = 0,

    /// <summary>Bit 0: payload is AES-encrypted.</summary>
    Encrypted = 0x0001,

    /// <summary>Bit 1: payload is zlib/deflate compressed.</summary>
    CompressedZlib = 0x0002,

    /// <summary>Bit 2: payload is Snappy compressed.</summary>
    CompressedSnappy = 0x0004,

    /// <summary>Bit 3: AES-GCM mode (only meaningful with <see cref="Encrypted"/>).</summary>
    AesGcm = 0x0008,
}
