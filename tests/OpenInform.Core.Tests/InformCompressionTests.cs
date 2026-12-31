using System.Text;
using OpenInform.Core.Inform;

namespace OpenInform.Core.Tests;

/// <summary>zlib codec (flag bit 1) and Snappy block codec (flag bit 2).</summary>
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

    // Compressed with UniFi's own org.xerial.snappy.Snappy 1.1.10.5.
    private const string XerialVector1Hex =
        "79887b225f74797065223a22696e666f726d222c226d6f64656c223a22555341474750524f11131c5f646973706c6179051b5c572d50726f2d4167677265676174696f6e222c2276657273010a903a22372e362e31312e3136353430222c226970223a223139322e3136382e332e323030227d";
    private const string XerialVector1Json =
        """{"_type":"inform","model":"USAGGPRO","model_display":"USW-Pro-Aggregation","version":"7.6.11.16540","ip":"192.168.3.200"}""";

    [Fact]
    public void Snappy_CompressDecompress_RoundTrips()
    {
        var codec = new SnappyInformCompression();
        byte[] data = Encoding.UTF8.GetBytes(
            """{"_type":"inform","mac":"aabbcc10002f","state":"default","cfgversion":"0123456789abcdef"}""");

        byte[] compressed = codec.Compress(data);
        Assert.NotEqual(data, compressed);

        Assert.Equal(data, codec.Decompress(compressed, defaultAuthKeyUsed: true));
        Assert.Equal(data, codec.Decompress(compressed, defaultAuthKeyUsed: false));
    }

    [Fact]
    public void Snappy_Decompress_DecodesXerialSnappyJavaBlock()
    {
        var codec = new SnappyInformCompression();
        byte[] compressed = Convert.FromHexString(XerialVector1Hex);

        byte[] decoded = codec.Decompress(compressed, defaultAuthKeyUsed: false);

        Assert.Equal(XerialVector1Json, Encoding.UTF8.GetString(decoded));
    }

    [Fact]
    public void Snappy_DecompressOverLimitWithDefaultKey_Throws()
    {
        var codec = new SnappyInformCompression();
        byte[] compressed = codec.Compress(new byte[InformEnvelope.MaxInformSize + 1]);

        var ex = Assert.Throws<InformProtocolException>(
            () => codec.Decompress(compressed, defaultAuthKeyUsed: true));
        Assert.Contains("exceeds limit for default authkey", ex.Message);
        Assert.Equal(400, ex.HttpStatus);
    }

    [Fact]
    public void Snappy_DecompressOverLimitWithDeviceKey_IsAllowed()
    {
        var codec = new SnappyInformCompression();
        byte[] big = new byte[InformEnvelope.MaxInformSize + 1];
        byte[] compressed = codec.Compress(big);

        Assert.Equal(big.Length, codec.Decompress(compressed, defaultAuthKeyUsed: false).Length);
    }

    [Fact]
    public void Snappy_DecompressInvalidBlock_ThrowsProtocolException400()
    {
        var codec = new SnappyInformCompression();
        var ex = Assert.Throws<InformProtocolException>(
            () => codec.Decompress([0xff, 0xff, 0xff, 0x0f, 0x00], defaultAuthKeyUsed: false));
        Assert.Equal(400, ex.HttpStatus);
        Assert.StartsWith("decompress failed", ex.Message);
    }

    [Fact]
    public void Snappy_Flag_IsCompressedSnappy()
    {
        Assert.Equal(InformFlags.CompressedSnappy, new SnappyInformCompression().Flag);
    }
}
