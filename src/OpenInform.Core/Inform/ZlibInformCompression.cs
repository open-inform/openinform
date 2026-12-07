using System.IO.Compression;

namespace OpenInform.Core.Inform;

/// <summary>
/// zlib/deflate compression (flag bit 1), matching java.util.zip.Deflater /
/// Inflater with the zlib wrapper on the wire.
/// </summary>
public sealed class ZlibInformCompression : IInformCompression
{
    public InformFlags Flag => InformFlags.CompressedZlib;

    public byte[] Compress(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    public byte[] Decompress(ReadOnlySpan<byte> data, bool defaultAuthKeyUsed)
    {
        try
        {
            using var input = new MemoryStream(data.ToArray());
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[2048];
            int total = 0;
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (defaultAuthKeyUsed && total > InformEnvelope.MaxInformSize)
                {
                    throw new InformProtocolException(
                        "decompress failed: uncompressed size exceeds limit for default authkey");
                }

                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new InformProtocolException($"decompress failed: {ex.Message}");
        }
    }
}
