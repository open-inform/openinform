namespace OpenInform.Core.Inform;

/// <summary>
/// Snappy compression (flag bit 2). Stub only: a later pass will back this
/// with the Snappier package (org.xerial.snappy.Snappy compatible framing).
/// </summary>
public sealed class SnappyInformCompression : IInformCompression
{
    public InformFlags Flag => InformFlags.CompressedSnappy;

    public byte[] Compress(ReadOnlySpan<byte> data)
    {
        throw new NotSupportedException(
            "Snappy compression is not implemented yet; the Snappier package will be added in a later pass.");
    }

    public byte[] Decompress(ReadOnlySpan<byte> data, bool defaultAuthKeyUsed)
    {
        throw new NotSupportedException(
            "Snappy decompression is not implemented yet; the Snappier package will be added in a later pass.");
    }
}
