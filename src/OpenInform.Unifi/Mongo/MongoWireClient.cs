using System.Buffers.Binary;
using System.Net.Sockets;

namespace OpenInform.Unifi.Mongo;

/// <summary>
/// Minimal MongoDB OP_MSG client for the loopback, no-auth mongod bundled
/// with the unifi extras (port of mongowire.py). One short TCP connection
/// per query; read-only usage.
/// </summary>
public sealed class MongoWireClient(string host, int port, string database)
{
    public const int OpMsg = 2013;

    private static int _requestId = Random.Shared.Next(1, 1 << 30);

    /// <summary>Runs a find and returns the first batch of documents.</summary>
    public async Task<IReadOnlyList<Dictionary<string, object?>>> FindAsync(
        string collection,
        Dictionary<string, object?> filter,
        int limit = 200,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["find"] = collection,
            ["filter"] = filter,
            ["limit"] = limit,
            ["$db"] = database,
        };
        var bodyBytes = BsonCodec.Encode(body);

        var payload = new byte[4 + 1 + bodyBytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0), 0); // flags
        payload[4] = 0; // section kind 0: single body document
        bodyBytes.CopyTo(payload, 5);

        var requestId = Interlocked.Increment(ref _requestId);
        var header = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0), 16 + payload.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), requestId);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), OpMsg);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port, timeoutCts.Token);
        var stream = tcp.GetStream();
        await stream.WriteAsync(header, timeoutCts.Token);
        await stream.WriteAsync(payload, timeoutCts.Token);

        var responseHeader = await ReadExactAsync(stream, 16, timeoutCts.Token);
        var responseLength = BinaryPrimitives.ReadInt32LittleEndian(responseHeader.AsSpan(0));
        var opCode = BinaryPrimitives.ReadInt32LittleEndian(responseHeader.AsSpan(12));
        if (opCode != OpMsg)
            throw new InvalidDataException($"Mongo wire: unexpected opcode {opCode}");

        var response = await ReadExactAsync(stream, responseLength - 16, timeoutCts.Token);
        // flags (i32) + section kind byte + body document
        if (response[4] != 0)
            throw new InvalidDataException("Mongo wire: unsupported response section kind");
        var doc = BsonCodec.Decode(response.AsSpan(5));

        if (doc.TryGetValue("ok", out var ok) && ok is double okNum && okNum == 0)
            throw new InvalidDataException($"Mongo find failed: {doc.GetValueOrDefault("errmsg")}");

        var cursor = (Dictionary<string, object?>)doc["cursor"]!;
        var batch = (List<object?>)cursor["firstBatch"]!;
        return batch.Cast<Dictionary<string, object?>>().ToList();
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0)
                throw new EndOfStreamException("Mongo wire: connection closed mid-message");
            read += n;
        }
        return buffer;
    }
}
