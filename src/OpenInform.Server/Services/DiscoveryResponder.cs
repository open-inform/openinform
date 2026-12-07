using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

/// <summary>
/// UBNT discovery responder (docs/protocol/02-discovery.md):
/// answers device discovery traffic on UDP 10001 so L2 discovery finds this
/// controller. Two packet shapes are answered (both observed on the wire):
/// the v1 query
/// <c>01 00 00 00</c> and the v2 self-announcement (<c>02 06</c> + length,
/// sent every ~5 s by factory firmware). The reply is a version-matched
/// announcement: header [version][cmd=0][BE16 TLV-block length], then TLVs
/// (1-byte type, 2-byte big-endian length, value): 0x01 identity MAC,
/// 0x02 interface addresses (10 bytes: 6 MAC + 4 IPv4, one TLV per
/// interface), 0x03 firmware, 0x0B name, 0x0C model, 0x20 inform URL.
/// </summary>
public sealed class DiscoveryResponder(
    IOptions<OpenInformOptions> options,
    ILogger<DiscoveryResponder> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    // Locally administered fallback when no usable NIC MAC is found.
    private static readonly byte[] FallbackMac = [0x02, 0x55, 0x42, 0x00, 0x00, 0x01]; // 02:"U""B":00:00:01

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var discovery = options.Value.Discovery;
        if (!discovery.Enabled)
        {
            logger.LogInformation("Discovery responder disabled by configuration");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.WhenAll(ListenAsync(stoppingToken), AnnouncePeriodicallyAsync(stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Discovery responder on UDP port {Port} failed; retrying in {Delay}s",
                    discovery.Port, RetryDelay.TotalSeconds);
                try
                {
                    await Task.Delay(RetryDelay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        var discovery = options.Value.Discovery;
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, discovery.Port));
        logger.LogInformation("UBNT discovery responder listening on UDP port {Port}", discovery.Port);

        while (!ct.IsCancellationRequested)
        {
            var received = await udp.ReceiveAsync(ct);
            var buffer = received.Buffer;

            // v1 query (01 00) and v2 self-announcement (02 06). Other
            // commands (challenge 0x02/0x82, 0x80) are not queries for us.
            if (buffer.Length < 4 || (buffer[0] != 1 && buffer[0] != 2))
                continue;
            if (buffer[1] != 0 && buffer[1] != 6)
                continue;

            var reply = BuildReply(buffer[0]);
            await udp.SendAsync(reply, received.RemoteEndPoint, ct);
        }
    }

    // Controllers also advertise themselves by broadcasting their
    // announcement (real one does this every 180 s; we do it more often so
    // factory devices pick up the inform URL quickly).
    private async Task AnnouncePeriodicallyAsync(CancellationToken ct)
    {
        var discovery = options.Value.Discovery;
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var target = new IPEndPoint(IPAddress.Broadcast, discovery.Port);

        while (!ct.IsCancellationRequested)
        {
            await udp.SendAsync(BuildReply(1), target, ct);
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        }
    }

    private byte[] BuildReply(byte version)
    {
        var discovery = options.Value.Discovery;
        var mac = ResolveMac(discovery);
        using var tlvs = new MemoryStream();

        WriteTlv(tlvs, 0x01, mac);
        foreach (var entry in ResolveAddresses(mac))
            WriteTlv(tlvs, 0x02, entry);
        WriteAsciiTlv(tlvs, 0x03, discovery.FirmwareVersion ?? ServerInfo.Version);
        WriteAsciiTlv(tlvs, 0x0B, discovery.Name ?? Environment.MachineName);
        WriteAsciiTlv(tlvs, 0x0C, discovery.Model);
        if (options.Value.InformUrl is { } informUrl)
            WriteAsciiTlv(tlvs, 0x20, informUrl);

        var tlvBlock = tlvs.ToArray();
        var reply = new byte[4 + tlvBlock.Length];
        reply[0] = version;
        reply[1] = 0; // cmd 0: controller announcement
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), (ushort)tlvBlock.Length);
        tlvBlock.CopyTo(reply, 4);
        return reply;
    }

    // One 10-byte value per interface: 6-byte MAC + 4-byte IPv4, matching
    // what devices emit (and what the real controller answers with).
    private static IEnumerable<byte[]> ResolveAddresses(byte[] identityMac)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var mac = nic.GetPhysicalAddress().GetAddressBytes();
            if (mac.Length != 6)
                mac = identityMac;

            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork
                    || IPAddress.IsLoopback(addr.Address))
                    continue;

                var entry = new byte[10];
                mac.CopyTo(entry, 0);
                addr.Address.GetAddressBytes().CopyTo(entry, 6);
                yield return entry;
            }
        }
    }

    private byte[] ResolveMac(DiscoveryOptions discovery)
    {
        if (discovery.Mac is { } configured
            && MacAddress.TryNormalize(configured, out var normalized))
        {
            return Convert.FromHexString(normalized);
        }

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            var address = nic.GetPhysicalAddress().GetAddressBytes();
            if (address.Length == 6)
                return address;
        }

        return FallbackMac;
    }

    private static void WriteAsciiTlv(MemoryStream ms, byte type, string value)
        => WriteTlv(ms, type, Encoding.ASCII.GetBytes(value));

    private static void WriteTlv(MemoryStream ms, byte type, byte[] value)
    {
        ms.WriteByte(type);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)value.Length);
        ms.Write(length);
        ms.Write(value);
    }
}
