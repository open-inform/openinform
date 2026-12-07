using OpenInform.Unifi.Mongo;

namespace OpenInform.Unifi.Tests;

/// <summary>
/// BSON codec round-trips and defensive decoding of the rare element types
/// a real Mongo document may carry (they must decode as null, not throw).
/// </summary>
public class BsonCodecTests
{
    [Fact]
    public void RoundTrip_AllSupportedTypes()
    {
        var objectId = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
        var binary = new byte[] { 20, 21, 22 };
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1790012687000).UtcDateTime;
        var doc = new Dictionary<string, object?>
        {
            ["str"] = "hello",
            ["boolean"] = true,
            ["i32"] = 42,
            ["i64"] = 9_000_000_000L,
            ["dbl"] = 2.5,
            ["nothing"] = null,
            ["oid"] = objectId,
            ["bin"] = binary,
            ["when"] = now,
            ["doc"] = new Dictionary<string, object?> { ["nested"] = "value" },
            ["arr"] = new List<object?> { "a", 1, false },
        };

        var decoded = BsonCodec.Decode(BsonCodec.Encode(doc));

        Assert.Equal("hello", decoded["str"]);
        Assert.Equal(true, decoded["boolean"]);
        Assert.Equal(42, decoded["i32"]);
        Assert.Equal(9_000_000_000L, decoded["i64"]);
        Assert.Equal(2.5, decoded["dbl"]);
        Assert.Null(decoded["nothing"]);
        Assert.Equal(objectId, decoded["oid"]);
        Assert.Equal(binary, decoded["bin"]);
        Assert.Equal(now, decoded["when"]);
        Assert.Equal("value", ((Dictionary<string, object?>)decoded["doc"]!)["nested"]);
        var arr = (List<object?>)decoded["arr"]!;
        Assert.Equal(new object?[] { "a", 1, false }, arr);
    }

    [Fact]
    public void Decode_DeviceDocShape_ReadsTheFieldsWeNeed()
    {
        // The fields MongoUnifiNeighborDb maps, in one doc.
        var doc = new Dictionary<string, object?>
        {
            ["_id"] = new byte[12],
            ["mac"] = "1c:6a:1b:10:00:36",
            ["model"] = "USL8A",
            ["adopted"] = true,
            ["last_seen"] = 1790012687,
            ["inform_url"] = "http://198.51.100.42:8080/inform",
            ["x_authkey"] = "0f1e2d3c4b5a69788796a5b4c3d2e1f0",
            ["cfgversion"] = "924b1180760c0a1c",
            ["port_overrides"] = new List<object?>(),
        };

        var decoded = BsonCodec.Decode(BsonCodec.Encode(doc));

        Assert.Equal("1c:6a:1b:10:00:36", decoded["mac"]);
        Assert.Equal(true, decoded["adopted"]);
        Assert.Equal(1790012687, decoded["last_seen"]);
        Assert.Equal("0f1e2d3c4b5a69788796a5b4c3d2e1f0", decoded["x_authkey"]);
    }

    [Fact]
    public void Decode_RareTypes_SkipAsNull()
    {
        // Hand-built doc: regex (0x0B), timestamp (0x11), decimal128 (0x13),
        // min key (0xFF), plus one real string to prove position recovery.
        var bytes = new List<byte>();
        void Elem(Action<List<byte>> write)
        {
            var el = new List<byte>();
            write(el);
            bytes.AddRange(el);
        }

        Elem(e => { e.Add(0x0B); e.AddRange("rx\0"u8); e.AddRange("abc\0"u8); e.AddRange("i\0"u8); });
        Elem(e => { e.Add(0x11); e.AddRange("ts\0"u8); e.AddRange(new byte[8]); });
        Elem(e => { e.Add(0x13); e.AddRange("dec\0"u8); e.AddRange(new byte[16]); });
        Elem(e => { e.Add(0xFF); e.AddRange("min\0"u8); });
        Elem(e =>
        {
            e.Add(0x02); e.AddRange("s\0"u8);
            var s = "after"u8.ToArray();
            e.AddRange(BitConverter.GetBytes(s.Length + 1));
            e.AddRange(s); e.Add(0);
        });
        bytes.Add(0);
        var docBytes = new List<byte>(BitConverter.GetBytes(bytes.Count + 4));
        docBytes.AddRange(bytes);

        var decoded = BsonCodec.Decode(docBytes.ToArray());

        Assert.Null(decoded["rx"]);
        Assert.Null(decoded["ts"]);
        Assert.Null(decoded["dec"]);
        Assert.Null(decoded["min"]);
        Assert.Equal("after", decoded["s"]);
    }
}
