using Snappier;

namespace OpenInform.Core.Inform;

/// <summary>
/// Snappy block compression (flag bit 2), compatible with
/// org.xerial.snappy.Snappy.compress / uncompress used by switch firmware.
/// </summary>
public sealed class SnappyInformCompression : IInformCompression
{
    public InformFlags Flag => InformFlags.CompressedSnappy;

    public byte[] Compress(ReadOnlySpan<byte> data) => Snappy.CompressToArray(data);

    public byte[] Decompress(ReadOnlySpan<byte> data, bool defaultAuthKeyUsed)
    {
        try
        {
            int uncompressedLength = Snappy.GetUncompressedLength(data);
            if (defaultAuthKeyUsed && uncompressedLength > InformEnvelope.MaxInformSize)
            {
                throw new InformProtocolException(
                    "decompress failed: uncompressed size exceeds limit for default authkey");
            }

            var options = new SnappyDecompressionOptions
            {
                MaxUncompressedLength = defaultAuthKeyUsed ? InformEnvelope.MaxInformSize : null,
            };
            return Snappy.DecompressToArray(data, options);
        }
        catch (InvalidDataException ex)
        {
            throw new InformProtocolException($"decompress failed: {ex.Message}");
        }
    }
}
