using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OpenInform.Server.Tests;

/// <summary>Factory variant that actually runs the UDP discovery responder.</summary>
public sealed class OpenInformDiscoveryFactory : OpenInformServerFactory
{
    public const int Port = 19001;

    protected override bool DiscoveryEnabled => true;

    protected override int DiscoveryPort => Port;
}

/// <summary>
/// The UBNT v1 discovery query (docs/protocol/02-discovery.md)
/// gets the echoed header plus the controller TLV set.
/// </summary>
public class DiscoveryResponderTests(OpenInformDiscoveryFactory factory) : IClassFixture<OpenInformDiscoveryFactory>
{
    [Fact]
    public async Task V1Query_GetsEchoedHeaderAndTlvSet()
    {
        _ = factory.Services; // force host start so the BackgroundService binds

        using var udp = new UdpClient();
        var query = new byte[] { 1, 0, 0, 0 };
        byte[]? reply = await SendUntilReply(udp, query);

        Assert.NotNull(reply);
        AssertReplyShape(reply, version: 1);
    }

    [Fact]
    public async Task V2Announcement_GetsVersionMatchedAnnouncement()
    {
        _ = factory.Services;

        using var udp = new UdpClient();
        // v2 self-announcement shape: 02 06 + BE16 length + one TLV.
        var query = new byte[] { 2, 6, 0, 9, 0x15, 0, 6, 1, 2, 3, 4, 5, 6 };
        byte[]? reply = await SendUntilReply(udp, query);

        Assert.NotNull(reply);
        AssertReplyShape(reply, version: 2);
    }

    private static async Task<byte[]?> SendUntilReply(UdpClient udp, byte[] query)
    {
        // The responder binds asynchronously with the host; retry while it starts.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await udp.SendAsync(query, new IPEndPoint(IPAddress.Loopback, OpenInformDiscoveryFactory.Port));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                return (await udp.ReceiveAsync(timeout.Token)).Buffer;
            }
            catch (OperationCanceledException)
            {
                // not bound yet, try again
            }
        }

        return null;
    }

    private static void AssertReplyShape(byte[] reply, byte version)
    {
        Assert.True(reply.Length > 4);
        Assert.Equal(version, reply[0]);
        Assert.Equal(0, reply[1]); // cmd 0: controller announcement
        var declaredLength = (reply[2] << 8) | reply[3];
        Assert.Equal(reply.Length - 4, declaredLength);

        var tlvs = ParseTlvs(reply[4..]);
        Assert.True(tlvs.TryGetValue(0x01, out var mac), "MAC TLV present");
        Assert.Equal(6, mac!.Length);
        Assert.True(tlvs.ContainsKey(0x02), "interface address TLV present");
        Assert.True(tlvs.ContainsKey(0x0C), "model TLV present");
        Assert.Equal(OpenInformServerFactory.InformUrl, Encoding.ASCII.GetString(tlvs[0x20]));
    }

    private static Dictionary<byte, byte[]> ParseTlvs(byte[] data)
    {
        var tlvs = new Dictionary<byte, byte[]>();
        var offset = 0;
        while (offset + 3 <= data.Length)
        {
            var type = data[offset];
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 1));
            offset += 3;
            if (offset + length > data.Length)
                break;
            tlvs[type] = data[offset..(offset + length)];
            offset += length;
        }

        return tlvs;
    }
}
