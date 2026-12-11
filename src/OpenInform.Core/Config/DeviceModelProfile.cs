namespace OpenInform.Core.Config;

/// <summary>
/// Per-model constants needed to render system_cfg. Every value here is
/// captured from the live-controller fixtures under tests/fixtures/
/// (docs/protocol/11-system-cfg.md), not derived from hardware specs:
/// devices without a fixture have no profile. Line sets that vary per radio
/// (blklst/acsdfs/freq) are captured per-radio.
/// </summary>
public enum DeviceModelKind
{
    /// <summary>fastapply switch: port VLANs via a separate switchport section (ProvisionModes.Fastapply).</summary>
    SwitchFastapply,

    /// <summary>Captured older switch generations embed per-port VLAN membership in system_cfg.</summary>
    SwitchLegacy,

    /// <summary>madwifi-driver access point (aaa.N + wireless.N per VAP).</summary>
    AccessPoint,

    /// <summary>Mobile broadband router with a bridge and mbb section.</summary>
    MobileBroadband,
}

public sealed record SwitchPortProfile(int Idx, string Name)
{
    /// <summary>Captured per-port PoE emission on supported switch families.</summary>
    public bool Poe { get; init; }
}

public sealed record RadioProfile(
    int Idx,
    string PhyName,
    string DevName,
    int AntennaGain,
    string IeeeMode,
    string Band)
{
    /// <summary>Captured only on the 2.4 GHz radio of U7-Pro-XG (radio.1.blklst).</summary>
    public string? Blklst { get; init; }

    /// <summary>Captured only on the 5 GHz radio of U7-Pro-XG (radio.2.acsdfs=disabled).</summary>
    public bool AcsDfs { get; init; }

    /// <summary>Captured only on the 6 GHz radio of U7-Pro-XG (radio.3.freq=0).</summary>
    public bool EmitFreqZero { get; init; }
}

public sealed record EtherlightColor(int Id, string Code);

public sealed record DeviceModelProfile(
    string Model,
    DeviceModelKind Kind,
    string? CountryCode,
    IReadOnlyList<SwitchPortProfile> Ports,
    IReadOnlyList<RadioProfile> Radios,
    bool Etherlight,
    bool Rps,
    bool Lcm,
    bool SwitchAclComment,
    string SshIfname,
    string UplinkIfname)
{
    /// <summary>
    /// ESP32-family switches (captured USW-Flex-2.5G-8/USM25G8P) get a sparser
    /// system_cfg: no analytics/dot1x/dhcp_snoop/lldpmed/port-security/sshd
    /// lines, and the legacy switch.vlan.tagged/untagged/exclude triple in
    /// place of the switch.vlan.N database.
    /// </summary>
    public bool Esp32Classic { get; init; }

    public bool SwitchQos { get; init; }

    public bool SwitchDot1x { get; init; } = true;

    public bool FastapplyPortVlanInSystemCfg { get; init; }

    public bool SwitchStp { get; init; } = true;

    public bool Hostname { get; init; }

    public string? LcmOrientation { get; init; }

    public bool SshdComment { get; init; } = true;

    public IReadOnlyList<EtherlightColor>? EtherlightNetworkColors { get; init; }

    /// <summary>
    /// Catalog of captured models. Unknown models return null; the provision
    /// flow logs and skips them rather than inventing a line set.
    /// </summary>
    public static DeviceModelProfile? ForModel(string? model) =>
        model is null ? null : Catalog.GetValueOrDefault(model);

    /// <summary>Every catalog entry (key = model string a device may report), for the supported-models API.</summary>
    public static IReadOnlyDictionary<string, DeviceModelProfile> KnownModels => Catalog;

    private static readonly Dictionary<string, DeviceModelProfile> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        // Captured: inform-usw-aggregation.json / setparam-usw-aggregation-baseline.json.
        ["USW-Aggregation"] = new DeviceModelProfile(
            "USW-Aggregation",
            DeviceModelKind.SwitchFastapply,
            CountryCode: null,
            Ports: Enumerable.Range(1, 8).Select(i => new SwitchPortProfile(i, $"SFP+ {i}")).ToList(),
            Radios: [],
            Etherlight: false,
            Rps: false,
            Lcm: true,
            SwitchAclComment: false,
            SshIfname: "eth0",
            UplinkIfname: "eth0"),

        // Captured: inform-usw-pro-max-24.json / setparam-usw-pro-max-24-baseline.json.
        ["USW-Pro-Max-24"] = UswProMax24,
        ["USPM24"] = UswProMax24Current,

        // Captured online on controller 9.0.108 / firmware 7.5.15.17146.
        ["USW-Pro-Max-16"] = UswProMax16,
        ["USPM16"] = UswProMax16,
        ["USW-Pro-Max-48"] = UswProMax48,
        ["USPM48"] = UswProMax48,
        ["USW-Pro-Aggregation"] = UswProAggregation,
        ["USAGGPRO"] = UswProAggregation,
        ["USW-Enterprise-24-PoE"] = UswEnterprise24Poe,
        ["US624P"] = UswEnterprise24Poe,

        // Captured: inform-u7-pro-xg-b.json / setparam-u7-pro-xg-b-with-fixture-ssid.json.
        ["U7-Pro-XG"] = U7ProXG,
        // The captured device reports model_display "U7-Pro-XG-B" in its informs.
        ["U7-Pro-XG-B"] = U7ProXG,

        // Captured: inform-u7-pro.json / setparam-u7-pro-baseline.json.
        ["U7PRO"] = U7Pro,
        ["U7-Pro"] = U7Pro,

        // Captured: inform-usw-flex-2-5g-8.json / setparam-usw-flex-2-5g-8-baseline.json.
        ["USM25G8P"] = UswFlex25G8P,
        // Captured: inform-usm25g8-nonp.json / setparam-usm25g8-nonp-baseline.json.
        // Same 10-port layout as the P variant but no PoE hardware; the real
        // controller pushes no poe lines to it. Do NOT alias the P profile:
        // pushing switch.port.N.poe to this model is what sent the test unit
        // dark (2026-09-21, cause not proven but the only structural delta).
        ["USM25G8"] = UswFlex25G8,
        ["USWED36"] = Uswed36,
        ["ECSAGG"] = EcsAggregation,
        ["USWF066"] = EcsAggregation,
        ["USXG24"] = UswEnterpriseXg24,

        // Simulation-only profile derived from the U5G configuration and controller path.
        ["U5G-Max-Outdoor"] = U5gMaxOutdoor,
        ["U5GMAXO"] = U5gMaxOutdoor,
    };

    private static DeviceModelProfile UswProMax24 => new(
        "USW-Pro-Max-24",
        DeviceModelKind.SwitchFastapply,
        CountryCode: null,
        Ports: NumberedPorts(24, "Port").Concat(NumberedPorts(2, "SFP+", 25, 1)).ToList(),
        Radios: [],
        Etherlight: true,
        Rps: true,
        Lcm: true,
        SwitchAclComment: true,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        Hostname = true,
    };

    private static DeviceModelProfile UswProMax24Current => UswProMax24 with
    {
        SwitchQos = true,
        LcmOrientation = "0",
        SshdComment = false,
        EtherlightNetworkColors =
        [
            new EtherlightColor(0, "5eff14"),
            new EtherlightColor(0, "ffffff"),
            new EtherlightColor(0, "ff05ef"),
            new EtherlightColor(1, "0544ff"),
            new EtherlightColor(0, "ff6c14"),
        ],
    };

    private static DeviceModelProfile Uswed36 => UswFlex25G8 with
    {
        FastapplyPortVlanInSystemCfg = true,
    };

    private static DeviceModelProfile UswProMax16 => new(
        "USW-Pro-Max-16",
        DeviceModelKind.SwitchFastapply,
        CountryCode: null,
        Ports: NumberedPorts(16, "Port").Concat(NumberedPorts(2, "SFP+", 17, 1)).ToList(),
        Radios: [],
        Etherlight: true,
        Rps: false,
        Lcm: true,
        SwitchAclComment: true,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        SwitchQos = true,
        Hostname = true,
        LcmOrientation = "0",
        SshdComment = false,
        EtherlightNetworkColors =
        [
            new EtherlightColor(4, "5eff14"),
            new EtherlightColor(0, "ffffff"),
            new EtherlightColor(2, "ff05ef"),
            new EtherlightColor(1, "0544ff"),
            new EtherlightColor(3, "ff6c14"),
        ],
    };

    private static DeviceModelProfile UswProMax48 => new(
        "USW-Pro-Max-48",
        DeviceModelKind.SwitchLegacy,
        CountryCode: null,
        Ports: NumberedPorts(48, "Port").Concat(NumberedPorts(4, "SFP+", 49, 1)).ToList(),
        Radios: [],
        Etherlight: true,
        Rps: true,
        Lcm: true,
        SwitchAclComment: true,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        SwitchQos = true,
        Hostname = true,
        LcmOrientation = "0",
        SshdComment = false,
        EtherlightNetworkColors =
        [
            new EtherlightColor(0, "5eff14"),
            new EtherlightColor(0, "ffffff"),
            new EtherlightColor(0, "ff05ef"),
            new EtherlightColor(1, "0544ff"),
            new EtherlightColor(0, "ff6c14"),
        ],
    };

    private static DeviceModelProfile UswProAggregation => new(
        "USW-Pro-Aggregation",
        DeviceModelKind.SwitchLegacy,
        CountryCode: null,
        Ports: NumberedPorts(28, "SFP+").Concat(NumberedPorts(4, "SFP28", 29, 29)).ToList(),
        Radios: [],
        Etherlight: false,
        Rps: true,
        Lcm: true,
        SwitchAclComment: true,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        SwitchQos = true,
        SwitchStp = false,
        Hostname = true,
        LcmOrientation = "0",
        SshdComment = false,
    };

    private static DeviceModelProfile UswEnterprise24Poe => new(
        "USW-Enterprise-24-PoE",
        DeviceModelKind.SwitchLegacy,
        CountryCode: null,
        Ports: NumberedPorts(24, "Port", poeThrough: 24)
            .Concat(NumberedPorts(2, "SFP+", 25, 1)).ToList(),
        Radios: [],
        Etherlight: false,
        Rps: true,
        Lcm: true,
        SwitchAclComment: true,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        SwitchQos = true,
        SwitchStp = false,
        Hostname = true,
        LcmOrientation = "0",
        SshdComment = false,
    };

    private static DeviceModelProfile EcsAggregation => new(
        "ECSAGG",
        DeviceModelKind.SwitchLegacy,
        CountryCode: null,
        Ports: NumberedPorts(48, "SFP28").Concat(NumberedPorts(6, "QSFP28", 49)).ToList(),
        Radios: [],
        Etherlight: true,
        Rps: false,
        Lcm: true,
        SwitchAclComment: true,
        SshIfname: "eth1",
        UplinkIfname: "eth1")
    {
        Hostname = true,
        SwitchDot1x = false,
        LcmOrientation = "0",
        SshdComment = false,
        EtherlightNetworkColors =
        [
            new EtherlightColor(0, "5eff14"),
            new EtherlightColor(0, "ffffff"),
            new EtherlightColor(2, "ff05ef"),
            new EtherlightColor(1, "0544ff"),
            new EtherlightColor(0, "ff6c14"),
        ],
    };

    private static DeviceModelProfile UswEnterpriseXg24 => new(
        "USXG24",
        DeviceModelKind.SwitchLegacy,
        CountryCode: null,
        Ports: NumberedPorts(24, "Port").Concat(NumberedPorts(2, "SFP28", 25, 25)).ToList(),
        Radios: [],
        Etherlight: false,
        Rps: true,
        Lcm: true,
        SwitchAclComment: true,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        SwitchQos = true,
        Hostname = true,
        LcmOrientation = "0",
        SshdComment = false,
    };

    private static IReadOnlyList<SwitchPortProfile> NumberedPorts(
        int count, string prefix, int first = 1, int nameFirst = 1, int poeThrough = 0) =>
        Enumerable.Range(0, count)
            .Select(offset => new SwitchPortProfile(first + offset, $"{prefix} {nameFirst + offset}")
            {
                Poe = first + offset <= poeThrough,
            })
            .ToList();

    private static DeviceModelProfile U5gMaxOutdoor => new(
        "U5G-Max-Outdoor",
        DeviceModelKind.MobileBroadband,
        CountryCode: null,
        Ports: [],
        Radios: [],
        Etherlight: false,
        Rps: false,
        Lcm: false,
        SwitchAclComment: false,
        SshIfname: "br0",
        UplinkIfname: "br0");

    private static DeviceModelProfile UswFlex25G8P => new(
        "USM25G8P",
        DeviceModelKind.SwitchFastapply,
        CountryCode: null,
        Ports: Enumerable.Range(1, 10).Select(i => new SwitchPortProfile(i, $"Port {i}") { Poe = i <= 8 }).ToList(),
        Radios: [],
        Etherlight: false,
        Rps: false,
        Lcm: false,
        SwitchAclComment: false,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        Esp32Classic = true,
        Hostname = true,
    };

    private static DeviceModelProfile UswFlex25G8 => new(
        "USM25G8",
        DeviceModelKind.SwitchFastapply,
        CountryCode: null,
        Ports: Enumerable.Range(1, 10).Select(i => new SwitchPortProfile(i, $"Port {i}")).ToList(),
        Radios: [],
        Etherlight: false,
        Rps: false,
        Lcm: false,
        SwitchAclComment: false,
        SshIfname: "eth0",
        UplinkIfname: "eth0")
    {
        Esp32Classic = true,
        Hostname = true,
    };

    // Property, not a field: the catalog initializer above references it,
    // and a static field declared after the catalog would still be null at
    // catalog init time.
    private static DeviceModelProfile U7Pro => new(
        "U7PRO",
        DeviceModelKind.AccessPoint,
        CountryCode: "840",
        Ports: [new SwitchPortProfile(1, "Port 1"), new SwitchPortProfile(2, "Port 2")],
        Radios: [],
        Etherlight: false,
        Rps: false,
        Lcm: false,
        SwitchAclComment: false,
        SshIfname: "br0",
        UplinkIfname: "br0");

    private static DeviceModelProfile U7ProXG => new(
        "U7-Pro-XG",
        DeviceModelKind.AccessPoint,
        CountryCode: "702",
        Ports: [new SwitchPortProfile(1, "Port 1")],
        Radios:
        [
            new RadioProfile(1, "wifi0", "ath0", 4, "11nght20", "2g") { Blklst = "12,2,13,3,14,4,5,7,8,9,10" },
            new RadioProfile(2, "wifi1", "ath1", 6, "11naht40", "5g") { AcsDfs = true },
            new RadioProfile(3, "wifi2", "ath3", 6, "11naht160", "6g") { EmitFreqZero = true },
        ],
        Etherlight: false,
        Rps: false,
        Lcm: false,
        SwitchAclComment: false,
        SshIfname: "br0",
        UplinkIfname: "br0");
}
