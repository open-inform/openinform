namespace OpenInform.Core.Inform;

/// <summary>
/// Payload compression for the inform envelope (flag bits 1 and 2).
/// </summary>
public interface IInformCompression
{
    /// <summary>The flag bit this codec corresponds to.</summary>
    InformFlags Flag { get; }

    byte[] Compress(ReadOnlySpan<byte> data);

    /// <summary>
    /// Decompresses. When <paramref name="defaultAuthKeyUsed"/> is true the
    /// decompressed size is capped at 10 MB (anti-zip-bomb for unadopted
    /// devices).
    /// </summary>
    byte[] Decompress(ReadOnlySpan<byte> data, bool defaultAuthKeyUsed);
}
