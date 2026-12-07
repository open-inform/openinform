using System.Buffers.Binary;
using System.Text;

namespace OpenInform.Unifi.Mongo;

/// <summary>
/// Minimal BSON codec for the subset of types a simple find against the
/// UniFi ace database returns (port of the proven mongowire.py helper).
/// Documents are Dictionary&lt;string, object?&gt;, arrays List&lt;object?&gt;,
/// ObjectId a 12-byte byte[], UTC datetime a DateTime. Rare element types
/// (regex, timestamp, decimal128, code, ...) are decoded as null rather
/// than failing the whole document - the UniFi schema drifts between
/// versions and we only read a handful of fields.
/// </summary>
public static class BsonCodec
{
    public static byte[] Encode(Dictionary<string, object?> doc)
    {
        using var ms = new MemoryStream(256);
        WriteDocument(ms, doc);
        return ms.ToArray();
    }

    private static void WriteDocument(Stream s, Dictionary<string, object?> doc)
    {
        using var body = new MemoryStream(256);
        foreach (var (key, value) in doc)
            WriteElement(body, key, value);
        body.WriteByte(0);
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(len, (int)body.Length + 4);
        s.Write(len);
        body.WriteTo(s);
    }

    private static void WriteCString(Stream s, string value)
    {
        s.Write(Encoding.UTF8.GetBytes(value));
        s.WriteByte(0);
    }

    private static void WriteElement(Stream s, string key, object? value)
    {
        switch (value)
        {
            case string str:
                s.WriteByte(0x02);
                WriteCString(s, key);
                var bytes = Encoding.UTF8.GetBytes(str);
                Span<byte> slen = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(slen, bytes.Length + 1);
                s.Write(slen);
                s.Write(bytes);
                s.WriteByte(0);
                break;
            case bool b:
                s.WriteByte(0x08);
                WriteCString(s, key);
                s.WriteByte(b ? (byte)1 : (byte)0);
                break;
            case int i:
                s.WriteByte(0x10);
                WriteCString(s, key);
                Span<byte> i32 = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(i32, i);
                s.Write(i32);
                break;
            case long l:
                s.WriteByte(0x12);
                WriteCString(s, key);
                Span<byte> i64 = stackalloc byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(i64, l);
                s.Write(i64);
                break;
            case double d:
                s.WriteByte(0x01);
                WriteCString(s, key);
                Span<byte> f64 = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleLittleEndian(f64, d);
                s.Write(f64);
                break;
            case Dictionary<string, object?> nested:
                s.WriteByte(0x03);
                WriteCString(s, key);
                WriteDocument(s, nested);
                break;
            case List<object?> list:
                s.WriteByte(0x04);
                WriteCString(s, key);
                var asDoc = new Dictionary<string, object?>(list.Count);
                for (var n = 0; n < list.Count; n++)
                    asDoc[n.ToString()] = list[n];
                WriteDocument(s, asDoc);
                break;
            case byte[] { Length: 12 } objectId:
                s.WriteByte(0x07);
                WriteCString(s, key);
                s.Write(objectId);
                break;
            case byte[] binary:
                s.WriteByte(0x05);
                WriteCString(s, key);
                Span<byte> blen = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(blen, binary.Length);
                s.Write(blen);
                s.WriteByte(0); // generic subtype
                s.Write(binary);
                break;
            case DateTime dt:
                s.WriteByte(0x09);
                WriteCString(s, key);
                Span<byte> ms = stackalloc byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(ms,
                    new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)).ToUnixTimeMilliseconds());
                s.Write(ms);
                break;
            case null:
                s.WriteByte(0x0A);
                WriteCString(s, key);
                break;
            default:
                throw new NotSupportedException($"BSON encode: unsupported {value.GetType()} for {key}");
        }
    }

    public static Dictionary<string, object?> Decode(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        return reader.ReadDocument();
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _data = data;
        private int _pos = 0;

        public Dictionary<string, object?> ReadDocument()
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(_pos, 4));
            var end = _pos + length;
            _pos += 4;
            var doc = new Dictionary<string, object?>();
            while (_pos < end - 1)
            {
                var type = _data[_pos++];
                var key = ReadCString();
                doc[key] = ReadValue(type);
            }
            _pos = end;
            return doc;
        }

        private string ReadCString()
        {
            var nul = _data.Slice(_pos).IndexOf((byte)0);
            var s = Encoding.UTF8.GetString(_data.Slice(_pos, nul));
            _pos += nul + 1;
            return s;
        }

        private string ReadString()
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(_pos, 4));
            _pos += 4;
            var s = Encoding.UTF8.GetString(_data.Slice(_pos, length - 1));
            _pos += length;
            return s;
        }

        private object? ReadValue(byte type)
        {
            switch (type)
            {
                case 0x01:
                    var d = BinaryPrimitives.ReadDoubleLittleEndian(_data.Slice(_pos, 8));
                    _pos += 8;
                    return d;
                case 0x02:
                    return ReadString();
                case 0x03:
                    return ReadDocument();
                case 0x04:
                    var arr = ReadDocument();
                    var list = new List<object?>(arr.Count);
                    for (var n = 0; n < arr.Count; n++)
                        list.Add(arr[n.ToString()]);
                    return list;
                case 0x05:
                    var blen = BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(_pos, 4));
                    _pos += 5; // length + subtype
                    var bin = _data.Slice(_pos, blen).ToArray();
                    _pos += blen;
                    return bin;
                case 0x07:
                    var oid = _data.Slice(_pos, 12).ToArray();
                    _pos += 12;
                    return oid;
                case 0x08:
                    var b = _data[_pos] != 0;
                    _pos += 1;
                    return b;
                case 0x09:
                    var msEpoch = BinaryPrimitives.ReadInt64LittleEndian(_data.Slice(_pos, 8));
                    _pos += 8;
                    return DateTimeOffset.FromUnixTimeMilliseconds(msEpoch).UtcDateTime;
                case 0x0A:
                    return null;
                case 0x10:
                    var i = BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(_pos, 4));
                    _pos += 4;
                    return i;
                case 0x12:
                    var l = BinaryPrimitives.ReadInt64LittleEndian(_data.Slice(_pos, 8));
                    _pos += 8;
                    return l;

                // Rare types: skip with a null value (see class remark).
                case 0x06: // undefined (deprecated)
                case 0xFF: // min key
                case 0x7F: // max key
                    return null;
                case 0x0B: // regex: two cstrings
                    _ = ReadCString();
                    _ = ReadCString();
                    return null;
                case 0x0D: // JavaScript code: string
                case 0x0E: // symbol (deprecated): string
                    _ = ReadString();
                    return null;
                case 0x0F: // code with scope: i32 total + string + document
                    var total = BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(_pos, 4));
                    _pos += total;
                    return null;
                case 0x0C: // DBPointer (deprecated): string + 12 bytes
                    _ = ReadString();
                    _pos += 12;
                    return null;
                case 0x11: // timestamp: u64
                    _pos += 8;
                    return null;
                case 0x13: // decimal128: 16 bytes
                    _pos += 16;
                    return null;
                default:
                    throw new NotSupportedException($"BSON decode: unsupported element type {type:#x}");
            }
        }
    }
}
