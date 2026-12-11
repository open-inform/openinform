using OpenInform.Core.Config;
using OpenInform.Data.Entities;

namespace OpenInform.Core.Tests;

public class MobileBroadbandConfigTests
{
    [Fact]
    public void Failover_RendersCompleteMobileProfileAndGre()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "U5GMAXO", ModelDisplay = "U5G-Max-Outdoor" },
            Context(MobileNetworkModes.Failover));

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        Assert.Contains("bridge.1.devname=br0", result.SystemCfg);
        Assert.Contains("dhcpc.1.devname=br0", result.SystemCfg);
        Assert.Contains("mbb.1.apn=fixture.apn", result.SystemCfg);
        Assert.Contains("mbb.1.pdp_type=IPv4v6", result.SystemCfg);
        Assert.Contains("mbb.gre.tunnel.ip=100.64.0.0", result.SystemCfg);
        Assert.Contains("mbb.gre.tunnel.netmask=255.255.255.254", result.SystemCfg);
        Assert.Contains("mbb.mode=failover", result.SystemCfg);
        Assert.Contains("sshd.1.ifname=br0", result.SystemCfg);
        Assert.Contains("unifi.key=fixture-device-key", result.SystemCfg);
        Assert.Contains("vlan.status=disabled", result.SystemCfg);
    }

    [Fact]
    public void PrimaryInternet_OmitsGreAndUsesDhcpHandoff()
    {
        var result = SystemCfgBuilder.Build(
            new Device { ModelDisplay = "U5G-Max-Outdoor" },
            Context(MobileNetworkModes.PrimaryInternet));

        Assert.NotNull(result);
        Assert.Contains("mbb.mode=primary_internet", result.SystemCfg);
        Assert.DoesNotContain("mbb.gre.tunnel.", result.SystemCfg);
        Assert.Contains("dhcpc.1.devname=br0", result.SystemCfg);
    }

    [Fact]
    public void U5gWithoutExplicitUplinkIntent_FailsClosed()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "U5GMAXO" },
            Context(MobileNetworkModes.Failover) with { MobileBroadband = null });

        Assert.Null(result);
    }

    [Fact]
    public void FailoverWithoutTunnelAddress_Throws()
    {
        var context = Context(MobileNetworkModes.Failover) with
        {
            MobileBroadband = Mobile(MobileNetworkModes.Failover) with { FailoverTunnelAddress = "" },
        };

        Assert.Throws<InvalidOperationException>(() => SystemCfgBuilder.Build(
            new Device { Model = "U5GMAXO" }, context));
    }

    private static ProvisionContext Context(string mode) => new()
    {
        ControllerVersion = "10.6.106",
        AnonymousControllerId = "fixture-controller-id",
        AnonymousSiteId = "fixture-site-id",
        ReporterId = "fixture-controller-id",
        SiteIdHex = "0123456789abcdef01234567",
        DeviceAuthKey = "fixture-device-key",
        Timezone = "UTC",
        Users = [new ProvisionUser("fixture-admin", "fixture-password-hash")],
        SyslogIp = "192.0.2.10",
        SyslogEncryptionKey = "fixture-syslog-key",
        MobileBroadband = Mobile(mode),
    };

    private static MobileBroadbandIntent Mobile(string mode) => new()
    {
        Mode = mode,
        FailoverTunnelAddress = "100.64.0.0",
        FailoverTunnelNetmask = "255.255.255.254",
        Apn = "fixture.apn",
        Iccid = "00000000000000000000",
        AuthType = "PAP",
        PdpType = "IPv4v6",
        Username = "fixture-user",
        Password = "fixture-password",
        Roaming = false,
    };
}
