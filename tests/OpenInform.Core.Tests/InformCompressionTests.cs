using System.Text;
using OpenInform.Core.Inform;

namespace OpenInform.Core.Tests;

/// <summary>zlib codec (flag bit 1) and the snappy stub (flag bit 2).</summary>
public class InformCompressionTests
{
    [Fact]
    public void Zlib_CompressDecompress_RoundTrips()
    {
        var codec = new ZlibInformCompression();
        byte[] data = Encoding.UTF8.GetBytes(
            """{"_type":"inform","mac":"aabbcc10002f","state":"default","cfgversion":"0123456789abcdef"}""");

        byte[] compressed = codec.Compress(data);
        Assert.NotEqual(data, compressed);

        Assert.Equal(data, codec.Decompress(compressed, defaultAuthKeyUsed: true));
        Assert.Equal(data, codec.Decompress(compressed, defaultAuthKeyUsed: false));
    }

    [Fact]
    public void Zlib_Flag_IsCompressedZlib()
    {
        Assert.Equal(InformFlags.CompressedZlib, new ZlibInformCompression().Flag);
    }

    [Fact]
    public void Zlib_DecompressOverLimitWithDefaultKey_Throws()
    {
        var codec = new ZlibInformCompression();
        byte[] compressed = codec.Compress(new byte[InformEnvelope.MaxInformSize + 1]);

        var ex = Assert.Throws<InformProtocolException>(
            () => codec.Decompress(compressed, defaultAuthKeyUsed: true));
        Assert.Contains("exceeds limit for default authkey", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Zlib_DecompressOverLimitWithDeviceKey_IsAllowed()
    {
        var codec = new ZlibInformCompression();
        byte[] big = new byte[InformEnvelope.MaxInformSize + 1];
        byte[] compressed = codec.Compress(big);

        Assert.Equal(big.Length, codec.Decompress(compressed, defaultAuthKeyUsed: false).Length);
    }

    [Fact]
    public void Snappy_Stub_CompressThrowsNotSupported()
    {
        var codec = new SnappyInformCompression();
        Assert.Throws<NotSupportedException>(() => codec.Compress([0x01, 0x02]));
    }

    [Fact]
    public void Snappy_Stub_DecompressThrowsNotSupported()
    {
        var codec = new SnappyInformCompression();
        Assert.Throws<NotSupportedException>(() => codec.Decompress([0x01, 0x02], defaultAuthKeyUsed: true));
    }

    [Fact]
    public void Snappy_Flag_IsCompressedSnappy()
    {
        Assert.Equal(InformFlags.CompressedSnappy, new SnappyInformCompression().Flag);
    }
}
