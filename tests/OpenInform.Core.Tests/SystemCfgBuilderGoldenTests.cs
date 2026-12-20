using System.Text.Json;
using OpenInform.Core.Config;
using OpenInform.Data.Entities;

namespace OpenInform.Core.Tests;

/// <summary>
/// Golden tests: the builder must reproduce the system_cfg line lists captured
/// from the live controller (tests/fixtures/setparam-*.json) exactly, in
/// order. Ordering is asserted because the captured generators emit a fixed
/// order and the device applies the file line by line; an order-insensitive
/// compare would hide emitter regressions. Values the capture scrubs
/// (unifi.key, passwords, syslog keys, ...) are compared by key only.
/// </summary>
public class SystemCfgBuilderGoldenTests
{
    private const string Sentinel = "SENTINEL-SECRET";

    [Fact]
    public void UswAggregation_Baseline_MatchesFixture()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USW-Aggregation" },
            BaseContext(syslogIp: "198.51.100.42"));

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-usw-aggregation-baseline", result.SystemCfg);
    }

    [Fact]
    public void UswAggregation_Vlan100Port3Override_MatchesFixture()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USW-Aggregation" },
            BaseContext(syslogIp: "198.51.100.42") with
            {
                Networks = [new Network { Name = "FixtureVLAN100", VlanId = 100 }],
                PortProfiles = new Dictionary<string, PortIntent>
                {
                    ["FixtureProfile"] = new() { NativeVlanId = 100 },
                },
                PortOverrides = [new DevicePortOverride(3, "FixtureProfile") { NativeVlanId = 100 }],
            });

        Assert.NotNull(result);
        AssertFixtureLines("setparam-usw-aggregation-vlan100-port3-override", result.SystemCfg);

        // Per-port VLAN membership is NOT in system_cfg on this generation;
        // it is delivered via the switchport section instead (doc 11).
        Assert.DoesNotContain("switch.port.3.vlan", result.SystemCfg);
        Assert.NotNull(result.SwitchportCfg);
        Assert.Contains("switchport.port.3.native=100", result.SwitchportCfg);
        Assert.Contains("switchport.port.3.profile=FixtureProfile", result.SwitchportCfg);
    }

    [Fact]
    public void UswProMax16_OnController9_MatchesBaselineFixture()
    {
        var result = SystemCfgBuilder.Build(new Device { Model = "USW-Pro-Max-16" }, ProMax16Context());

        Assert.NotNull(result);
        AssertFixtureLines("setparam-usw-pro-max-16-baseline", result.SystemCfg);
    }

    [Fact]
    public void UswProMax16_PortOverride_UsesFastapplySwitchport()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USW-Pro-Max-16" },
            ProMax16Context() with
            {
                PortProfiles = new Dictionary<string, PortIntent>
                {
                    ["FixtureProfile"] = new() { NativeVlanId = 4 },
                },
                PortOverrides = [new DevicePortOverride(16, "FixtureProfile") { NativeVlanId = 4 }],
            });

        Assert.NotNull(result);
        AssertFixtureLines("setparam-usw-pro-max-16-baseline", result.SystemCfg);
        Assert.DoesNotContain("switch.port.16.vlan", result.SystemCfg);
        Assert.NotNull(result.SwitchportCfg);
        Assert.Contains("switchport.port.16.native=4", result.SwitchportCfg);
        Assert.Contains("switchport.port.16.profile=FixtureProfile", result.SwitchportCfg);
    }

    [Fact]
    public void Uspm16BoardCode_UsesExactProMax16Profile()
    {
        Assert.Equal("USW-Pro-Max-16", DeviceModelProfile.ForModel("USPM16")?.Model);
    }

    [Fact]
    public void UswProMax48_LegacyBaseline_MatchesFixture()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USW-Pro-Max-48", Name = "switch-04" },
            LegacyContext());

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-usw-pro-max-48-baseline", result.SystemCfg);
    }

    [Fact]
    public void UswProAggregation_LegacyBaseline_MatchesFixture()
    {
        var overrides = Enumerable.Range(1, 32).Select(p => LegacyPort(
            p,
            native: p switch
            {
                13 or 15 or 17 or 19 => 3,
                14 or 16 or 18 or 20 => 4,
                >= 21 and <= 28 => 2,
                _ => null,
            },
            fixed10G: p is >= 11 and <= 28 or >= 30,
            omitVlanMembership: p == 30)).ToList();
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USW-Pro-Aggregation", Name = "switch-01" },
            LegacyContext(2, 3, 4) with { PortOverrides = overrides });

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-usw-pro-aggregation-baseline", result.SystemCfg);
    }

    [Fact]
    public void UswEnterprise24Poe_LegacyBaseline_MatchesFixture()
    {
        var overrides = Enumerable.Range(1, 26).Select(p => LegacyPort(
            p,
            native: p is >= 1 and <= 9 or 25 ? 2 : null,
            fixed10G: p == 26,
            isolation: p is 25 or 26)).ToList();
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USW-Enterprise-24-PoE", Name = "switch-02" },
            LegacyContext(2) with { PortOverrides = overrides });

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-usw-enterprise-24-poe-baseline", result.SystemCfg);
    }

    [Theory]
    [InlineData("USPM48", "USW-Pro-Max-48")]
    [InlineData("USAGGPRO", "USW-Pro-Aggregation")]
    [InlineData("US624P", "USW-Enterprise-24-PoE")]
    public void LegacyBoardCodes_UseExactModelProfiles(string boardCode, string displayModel)
    {
        Assert.Equal(displayModel, DeviceModelProfile.ForModel(boardCode)?.Model);
    }

    [Fact]
    public void FastapplyRejectsDirectPhysicalOverride()
    {
        var context = ProMax16Context() with
        {
            PortOverrides = [new DevicePortOverride(1, null) { SpeedMbps = 10000 }],
        };
        Assert.Throws<InvalidOperationException>(() =>
            SystemCfgBuilder.Build(new Device { Model = "USW-Pro-Max-16" }, context));
    }

    [Fact]
    public void FastapplyRejectsPhysicalSettingsInheritedFromProfile()
    {
        var context = ProMax16Context() with
        {
            PortProfiles = new Dictionary<string, PortIntent>(StringComparer.OrdinalIgnoreCase)
            {
                ["10G"] = new() { NativeVlanId = 1, SpeedMbps = 10000 },
            },
            PortOverrides = [new DevicePortOverride(1, "10G")],
        };
        Assert.Throws<InvalidOperationException>(() =>
            SystemCfgBuilder.Build(new Device { Model = "USW-Pro-Max-16" }, context));
    }

    [Fact]
    public void UswProMax24_Baseline_MatchesFixture()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USW-Pro-Max-24" },
            BaseContext(syslogIp: "198.51.100.31"));

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-usw-pro-max-24-baseline", result.SystemCfg);
    }

    [Fact]
    public void U7ProXG_WithFixtureSsid_MatchesFixture()
    {
        const string elementSsid = "openinform-fixture-mesh-xg";
        const string vwireSsid = "openinform-fixture-vwire-xg";

        MeshVapIntent Element(string phy, string dev) =>
            new(elementSsid, phy, dev, Sentinel, "user", ElementAdopt: true, BgaFilter: true) { Id = "1" };
        MeshVapIntent Vwire(string phy, string dev) =>
            new(vwireSsid, phy, dev, Sentinel, "downlink", ElementAdopt: false, BgaFilter: false)
            {
                MeshPsk = Sentinel,
            };

        var result = SystemCfgBuilder.Build(
            new Device { Model = "U7-Pro-XG" },
            BaseContext(syslogIp: "198.51.100.42") with
            {
                WifiNetworks =
                [
                    new WifiNetwork
                    {
                        Id = 2, // captured aaa.6/7.id=2 (the second wlanconf on the site)
                        Ssid = "FixtureSSID",
                        Security = WifiSecurity.Wpa2,
                        Passphrase = Sentinel,
                        Bands = "2g,5g",
                    },
                ],
                MeshVaps =
                [
                    Element("wifi0", "ath0"),
                    Element("wifi1", "ath1"),
                    Vwire("wifi1", "vwire2"),
                    Element("wifi2", "ath3"),
                    Vwire("wifi2", "vwire4"),
                ],
                IappKeysBySsid = new Dictionary<string, string> { ["FixtureSSID"] = Sentinel },
            });

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-u7-pro-xg-b-with-fixture-ssid", result.SystemCfg);
    }

    [Fact]
    public void UswFlex25G8_Baseline_MatchesFixture()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USM25G8P" },
            BaseContext(syslogIp: "198.51.100.42"));

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-usw-flex-2-5g-8-baseline", result.SystemCfg);
    }

    [Fact]
    public void UswFlex25G8_NonPoe_Baseline_MatchesFixture()
    {
        var result = SystemCfgBuilder.Build(
            new Device { Model = "USM25G8" },
            BaseContext(syslogIp: "198.51.100.31", siteIdHex: "e8ff2ea763d55f2114e89c37"));

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        AssertFixtureLines("setparam-usm25g8-nonp-baseline", result.SystemCfg);
    }

    private static ProvisionContext LegacyContext(params int[] vlanIds) =>
        BaseContext("198.51.100.4", "5625718b20e00c898d15644f", "9.0.108") with
        {
            Networks = vlanIds.Select(id => new Network
            {
                Name = $"VLAN{id}",
                VlanId = id,
                Purpose = "vlan-only",
            }).ToList(),
        };

    private static DevicePortOverride LegacyPort(
        int portIdx,
        int? native = null,
        bool fixed10G = false,
        bool omitVlanMembership = false,
        bool isolation = false) => new(portIdx, null)
    {
        NativeVlanId = native,
        Autoneg = fixed10G ? false : null,
        Duplex = fixed10G ? true : null,
        SpeedMbps = fixed10G ? 10000 : null,
        OmitVlanMembership = omitVlanMembership ? true : null,
        Isolation = isolation ? true : null,
    };

    private static ProvisionContext ProMax16Context() =>
        BaseContext("198.51.100.4", "5625718b20e00c898d15644f", "9.0.108") with
        {
            Networks = new[] { 2, 3, 4 }.Select(id => new Network
            {
                Name = $"VLAN{id}",
                VlanId = id,
                Purpose = "vlan-only",
            }).ToList(),
        };

    private static ProvisionContext BaseContext(
        string syslogIp,
        string siteIdHex = "e75fab230fdec380d0662f71",
        string controllerVersion = "10.6.106") => new()
    {
        ControllerVersion = controllerVersion,
        AnonymousControllerId = Sentinel,
        AnonymousSiteId = Sentinel,
        ReporterId = Sentinel,
        SiteIdHex = siteIdHex,
        DeviceAuthKey = Sentinel,
        WeventKey = Sentinel,
        Timezone = "EST5EDT,M3.2.0,M11.1.0",
        Users = [new ProvisionUser("admin", Sentinel)],
        SyslogIp = syslogIp,
        SyslogEncryptionKey = Sentinel,
    };

    private static void AssertFixtureLines(string fixtureName, string actual)
    {
        var expected = LoadFixture(fixtureName)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var actualLines = actual.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var mismatches = new List<string>();
        var count = Math.Max(expected.Length, actualLines.Length);
        for (var i = 0; i < count; i++)
        {
            var exp = i < expected.Length ? expected[i] : "<missing>";
            var act = i < actualLines.Length ? actualLines[i] : "<missing>";
            // Scrubbed values: the key must match and the value must be
            // present (an empty unifi.key is a captured misbehavior); the
            // exact value is unknowable.
            if (exp.Contains("<scrubbed", StringComparison.Ordinal))
            {
                if (KeyOf(exp) != KeyOf(act))
                    mismatches.Add($"line {i}: expected key {KeyOf(exp)}, got {act}");
                else if (act.Length == KeyOf(act).Length + 1)
                    mismatches.Add($"line {i}: empty value for {KeyOf(exp)}");
            }
            else if (exp != act)
            {
                mismatches.Add($"line {i}: expected '{exp}', got '{act}'");
            }

            if (mismatches.Count >= 20)
                break;
        }

        Assert.True(mismatches.Count == 0,
            $"{fixtureName}: {mismatches.Count} mismatch(es) " +
            $"(expected {expected.Length} lines, got {actualLines.Length}):\n" +
            string.Join('\n', mismatches));
    }

    private static string KeyOf(string line) =>
        line.Split('=', 2)[0];

    private static string LoadFixture(string name)
    {
        var path = Path.Combine(FixturesDir(), name + ".json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("system_cfg").GetString()!;
    }

    private static string FixturesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenInform.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "tests", "fixtures");
    }
}
