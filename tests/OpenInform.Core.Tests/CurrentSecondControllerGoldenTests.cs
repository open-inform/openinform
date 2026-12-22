using System.Text.RegularExpressions;
using OpenInform.Core.Config;
using OpenInform.Data.Entities;

namespace OpenInform.Core.Tests;

public sealed class CurrentSecondControllerGoldenTests
{
    private const string Sentinel = "SENTINEL-SECRET";

    private static readonly Regex PortLine = new(
        @"^switch\.port\.(\d+)\.([^=]+)=(.*)$", RegexOptions.Compiled);
    private static readonly Regex VlanIdLine = new(
        @"^switch\.vlan\.(\d+)\.id=", RegexOptions.Compiled);
    private static readonly Regex VlanModeLine = new(
        @"^switch\.vlan\.(\d+)\.port\.(\d+)\.mode=(untagged|tagged|exclude)$", RegexOptions.Compiled);

    private static readonly HashSet<string> KnownPortKeys =
    [
        "name", "autoneg", "duplex", "speed", "poe", "isolation", "pvid",
        "lldpmed.opmode", "lldpmed.topology_notify", "stp.port_mode", "keepalive",
        "opmode", "mirror_port", "port-security",
        "vlan.tagged", "vlan.untagged", "vlan.exclude", "vlan.voice",
    ];

    [Theory]
    [InlineData("uspm16-active", "USW-Pro-Max-16", false)]
    [InlineData("uspm16-canary", "USW-Pro-Max-16", false)]
    [InlineData("uspm24", "USPM24", false)]
    [InlineData("uswed36", "USWED36", false)]
    [InlineData("us624p", "USW-Enterprise-24-PoE", true)]
    [InlineData("usaggpro", "USW-Pro-Aggregation", true)]
    [InlineData("uspm48", "USW-Pro-Max-48", true)]
    [InlineData("uswf066", "USWF066", true)]
    [InlineData("usxg24", "USXG24", true)]
    public void CurrentSystemCfg_MatchesFixture(string fixture, string model, bool legacy)
    {
        var fixtureName = $"setparam-current-{fixture}";
        var lines = GoldenFixture.LoadSystemCfg(fixtureName)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var context = CapturedContext(lines, legacy);
        var result = SystemCfgBuilder.Build(
            new Device { Model = model, Name = Value(lines, "resolv.host.1.name") is null ? null : "current" }, context);

        Assert.NotNull(result);
        if (legacy)
            Assert.Null(result.SwitchportCfg);
        GoldenFixture.AssertSystemCfg(fixtureName, result.SystemCfg);
    }

    [Theory]
    [InlineData("inform-current-us624p", "USW-Enterprise-24-PoE")]
    [InlineData("inform-current-usaggpro", "USW-Pro-Aggregation")]
    [InlineData("inform-current-uspm16-active", "USW-Pro-Max-16")]
    [InlineData("inform-current-uspm16-canary", "USW-Pro-Max-16")]
    [InlineData("inform-current-uswed36", "USM25G8")]
    public void CurrentInform_UsesKnownModelProfile(string fixtureName, string expectedModel)
    {
        using var doc = GoldenFixture.LoadDocument(fixtureName);
        var reportedModel = doc.RootElement.GetProperty("inform").GetProperty("model").GetString();
        Assert.Equal(expectedModel, DeviceModelProfile.ForModel(reportedModel)?.Model);
    }

    [Fact]
    public void FastapplyRejectsMirrorIntent()
    {
        var lines = GoldenFixture.LoadSystemCfg("setparam-current-uspm16-canary")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var context = CapturedContext(lines, legacy: false) with
        {
            PortOverrides = [new DevicePortOverride(1, null) { OpMode = "mirror", MirrorPort = 2 }],
        };
        Assert.Throws<InvalidOperationException>(() =>
            SystemCfgBuilder.Build(new Device { Model = "USW-Pro-Max-16" }, context));
    }

    [Fact]
    public void MirrorDestinationCannotBeAnotherMirrorSource()
    {
        var lines = GoldenFixture.LoadSystemCfg("setparam-current-usxg24")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var context = CapturedContext(lines, legacy: true) with
        {
            PortOverrides =
            [
                new DevicePortOverride(1, null) { OpMode = "mirror", MirrorPort = 2 },
                new DevicePortOverride(2, null) { OpMode = "mirror", MirrorPort = 1 },
            ],
        };
        var error = Assert.Throws<InvalidOperationException>(() =>
            SystemCfgBuilder.Build(new Device { Model = "USXG24" }, context));
        Assert.Contains("destination", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ProvisionContext CapturedContext(string[] lines, bool legacy) => new()
    {
        ControllerVersion = Value(lines, "unifi.version") ?? "9.0.108",
        AnonymousControllerId = Sentinel,
        AnonymousSiteId = Sentinel,
        ReporterId = Sentinel,
        SiteIdHex = Value(lines, "unifi.siteid") ?? "000000000000000000000001",
        DeviceAuthKey = Sentinel,
        WeventKey = Sentinel,
        Timezone = Value(lines, "system.timezone") ?? "EST5EDT,M3.2.0,M11.1.0",
        Users = [new ProvisionUser("admin", Sentinel)],
        SyslogIp = Value(lines, "syslog.remote.1.ip") ?? "192.0.2.4",
        SyslogEncryptionKey = Sentinel,
        Networks = lines.Select(line => VlanIdLine.Match(line)).Where(match => match.Success)
            .Select(match => int.Parse(match.Groups[1].Value))
            .Select(vlan => new Network { Name = $"VLAN{vlan}", VlanId = vlan, Purpose = "vlan-only" })
            .ToList(),
        PortOverrides = ParsePorts(lines, vlanOnly: !legacy),
        EtherlightNetworkColors = ParseEtherlightColors(lines),
    };

    private static IReadOnlyList<DeviceEtherlightColor>? ParseEtherlightColors(string[] lines)
    {
        var colors = new Dictionary<int, Dictionary<string, string>>();
        foreach (var line in lines)
        {
            var parts = line.Split('=', 2);
            if (parts.Length != 2 || !parts[0].StartsWith("switch.etherlight.mode.2.color.", StringComparison.Ordinal))
                continue;
            var key = parts[0].Split('.');
            var slot = int.Parse(key[^2]);
            if (!colors.TryGetValue(slot, out var values))
                colors[slot] = values = [];
            values[key[^1]] = parts[1];
        }
        return colors.Count == 0
            ? null
            : colors.OrderBy(pair => pair.Key).Select(pair => new DeviceEtherlightColor(
                pair.Key, int.Parse(pair.Value["id"]), pair.Value["code"])).ToArray();
    }

    private static IReadOnlyList<DevicePortOverride> ParsePorts(string[] lines, bool vlanOnly)
    {
        var ports = new Dictionary<int, Dictionary<string, string>>();
        var memberships = new Dictionary<int, List<(int Vlan, string Mode)>>();
        foreach (var line in lines)
        {
            var portMatch = PortLine.Match(line);
            if (portMatch.Success)
            {
                var index = int.Parse(portMatch.Groups[1].Value);
                var key = portMatch.Groups[2].Value;
                Assert.Contains(key, KnownPortKeys);
                if (!ports.TryGetValue(index, out var values))
                    ports[index] = values = [];
                values[key] = portMatch.Groups[3].Value;
                continue;
            }
            var vlanMatch = VlanModeLine.Match(line);
            if (vlanMatch.Success)
            {
                var vlan = int.Parse(vlanMatch.Groups[1].Value);
                var index = int.Parse(vlanMatch.Groups[2].Value);
                if (!memberships.TryGetValue(index, out var entries))
                    memberships[index] = entries = [];
                entries.Add((vlan, vlanMatch.Groups[3].Value));
            }
        }

        return ports.Where(pair => !vlanOnly || memberships.ContainsKey(pair.Key)).Select(pair =>
        {
            var index = pair.Key;
            var values = pair.Value;
            memberships.TryGetValue(index, out var member);
            member ??= [];
            var opMode = values.GetValueOrDefault("opmode");
            var native = values.TryGetValue("pvid", out var pvid)
                ? int.Parse(pvid)
                : member.Where(entry => entry.Mode == "untagged").Select(entry => (int?)entry.Vlan).FirstOrDefault();
            return new DevicePortOverride(index, null)
            {
                NativeVlanId = native,
                TaggedVlanIds = member.Where(entry => entry.Mode == "tagged").Select(entry => entry.Vlan).ToArray(),
                ExcludedVlanIds = member.Where(entry => entry.Mode == "exclude").Select(entry => entry.Vlan).ToArray(),
                OmitVlanMembership = member.Count > 0 ? false : opMode != "mirror" ? true : null,
                PoeMode = vlanOnly ? null : values.GetValueOrDefault("poe"),
                Enabled = opMode == "disabled" ? false : null,
                Autoneg = vlanOnly ? null : BoolValue(values, "autoneg"),
                SpeedMbps = !vlanOnly && values.TryGetValue("speed", out var speed) ? int.Parse(speed) : null,
                Duplex = vlanOnly ? null : BoolValue(values, "duplex"),
                Isolation = !vlanOnly && values.GetValueOrDefault("isolation") == "enabled" ? true : null,
                Keepalive = vlanOnly ? null : BoolValue(values, "keepalive"),
                StpPortMode = vlanOnly ? null : BoolValue(values, "stp.port_mode"),
                LldpMedEnabled = vlanOnly ? null : BoolValue(values, "lldpmed.opmode"),
                LldpMedTopologyNotify = vlanOnly ? null : BoolValue(values, "lldpmed.topology_notify"),
                PortSecurity = vlanOnly ? null : BoolValue(values, "port-security"),
                OpMode = opMode == "mirror" ? "mirror" : null,
                MirrorPort = values.TryGetValue("mirror_port", out var target) ? int.Parse(target) : null,
            };
        }).ToList();
    }

    private static bool? BoolValue(Dictionary<string, string> values, string key) =>
        values.GetValueOrDefault(key) switch
        {
            "enabled" => true,
            "disabled" => false,
            _ => null,
        };

    private static string? Value(IEnumerable<string> lines, string key) =>
        lines.Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2 && parts[0] == key)
            .Select(parts => parts[1]).FirstOrDefault();
}
