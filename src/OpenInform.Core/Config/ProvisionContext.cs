using OpenInform.Data.Entities;

namespace OpenInform.Core.Config;

/// <summary>Valid values for <see cref="Device.ProvisionMode"/>.</summary>
public static class ProvisionModes
{
    /// <summary>
    /// Default. Captured USW-Aggregation / USW-Pro-Max-24 behavior: per-port
    /// VLAN membership is delivered via a separate "switchport" provision
    /// section, never as system_cfg keys (docs/protocol/11-system-cfg.md).
    /// </summary>
    public const string Fastapply = "fastapply";

    /// <summary>
    /// Older generations: per-port VLAN membership is carried in system_cfg
    /// through switch.vlan.V.port.N.mode.
    /// </summary>
    public const string Legacy = "legacy";
}

/// <summary>Shared port settings; null values inherit the profile or model default.</summary>
public record PortIntent
{
    public int? NativeVlanId { get; init; }
    public IReadOnlyList<int>? TaggedVlanIds { get; init; }
    public IReadOnlyList<int>? ExcludedVlanIds { get; init; }
    public bool? OmitVlanMembership { get; init; }
    public string? PoeMode { get; init; }
    public bool? Enabled { get; init; }
    public bool? Autoneg { get; init; }
    public int? SpeedMbps { get; init; }
    public bool? Duplex { get; init; }
    public bool? Isolation { get; init; }
    public bool? Keepalive { get; init; }
    public bool? StpPortMode { get; init; }
    public bool? LldpMedEnabled { get; init; }
    public bool? LldpMedTopologyNotify { get; init; }
    public bool? PortSecurity { get; init; }
    public string? OpMode { get; init; }
    public int? MirrorPort { get; init; }

    public static PortIntent Resolve(PortIntent? profile, PortIntent? overrides) => new()
    {
        NativeVlanId = overrides?.NativeVlanId ?? profile?.NativeVlanId,
        TaggedVlanIds = overrides?.TaggedVlanIds ?? profile?.TaggedVlanIds,
        ExcludedVlanIds = overrides?.ExcludedVlanIds ?? profile?.ExcludedVlanIds,
        OmitVlanMembership = overrides?.OmitVlanMembership ?? profile?.OmitVlanMembership,
        PoeMode = overrides?.PoeMode ?? profile?.PoeMode,
        Enabled = overrides?.Enabled ?? profile?.Enabled,
        Autoneg = overrides?.Autoneg ?? profile?.Autoneg,
        SpeedMbps = overrides?.SpeedMbps ?? profile?.SpeedMbps,
        Duplex = overrides?.Duplex ?? profile?.Duplex,
        Isolation = overrides?.Isolation ?? profile?.Isolation,
        Keepalive = overrides?.Keepalive ?? profile?.Keepalive,
        StpPortMode = overrides?.StpPortMode ?? profile?.StpPortMode,
        LldpMedEnabled = overrides?.LldpMedEnabled ?? profile?.LldpMedEnabled,
        LldpMedTopologyNotify = overrides?.LldpMedTopologyNotify ?? profile?.LldpMedTopologyNotify,
        PortSecurity = overrides?.PortSecurity ?? profile?.PortSecurity,
        OpMode = overrides?.OpMode ?? profile?.OpMode,
        MirrorPort = overrides?.MirrorPort ?? profile?.MirrorPort,
    };
}

/// <summary>A per-port assignment from <see cref="Device.PortOverridesJson"/>.</summary>
public sealed record DevicePortOverride(int PortIdx, string? Profile) : PortIntent;

public sealed record DeviceEtherlightColor(int Slot, int Id, string Code);

public static class EtherlightIntent
{
    public static string? Validate(IReadOnlyList<DeviceEtherlightColor>? colors)
    {
        if (colors is null) return null;
        if (colors.Select(color => color.Slot).Distinct().Count() != colors.Count)
            return "Each etherlight color slot may appear at most once.";
        foreach (var color in colors)
        {
            if (color.Slot is < 1 or > 5)
                return "Etherlight color slots must be between 1 and 5.";
            if (color.Id is < 0 or > 4)
                return "Etherlight network IDs must be between 0 and 4.";
            if (color.Code is null || color.Code.Length != 6 || !color.Code.All(Uri.IsHexDigit))
                return "Etherlight colors must be six hexadecimal RGB characters.";
        }
        return null;
    }
}

/// <summary>
/// A site admin user as pushed into the system_cfg "# users" section.
/// Password must be a SHA-512 crypt ($6$...) string: the fixture captures it
/// as users.1.password.
/// </summary>
public sealed record ProvisionUser(string Name, string PasswordCrypt);

/// <summary>
/// A meshed AP VAP (element_adopt / wireless-uplink vwire). These are
/// runtime-discovered on the real controller, not site intent; they must be
/// supplied from the device capture so the AP golden fixture can reproduce.
/// Values not derivable from the site model are carried here explicitly and
/// are captured-not-derived.
/// </summary>
public sealed record MeshVapIntent(
    string Ssid,
    string RadioPhy,
    string DevName,
    string Psk,
    string Usage,
    bool ElementAdopt,
    bool BgaFilter)
{
    /// <summary>id line: captured present on element VAPs and user SSIDs, absent on vwire.</summary>
    public string? Id { get; init; }

    /// <summary>hide_ssid: captured true on element/vwire VAPs.</summary>
    public bool HideSsid { get; init; } = true;

    /// <summary>mesh.psk; only the vwire with Usage "downlink" triggers the # mesh block.</summary>
    public string MeshPsk { get; init; } = "";
}

/// <summary>
/// Everything <see cref="SystemCfgBuilder"/> needs that does not live on the
/// Device row: controller identity, site intent (VLAN networks, SSIDs, admin
/// users) and captured site/telemetry endpoints.
/// </summary>
public sealed record ProvisionContext
{
    // --- controller identity (unifi.* section) ---
    public required string ControllerVersion { get; init; }
    public required string AnonymousControllerId { get; init; }
    public required string AnonymousSiteId { get; init; }
    public required string ReporterId { get; init; }

    /// <summary>24-hex site id (Mongo ObjectId on the real controller).</summary>
    public required string SiteIdHex { get; init; }

    /// <summary>unifi.key: the per-device inform authkey.</summary>
    public required string DeviceAuthKey { get; init; }

    /// <summary>unifi.mcip and switch.wevent.mcip: captured 239.254.127.63.</summary>
    public string MulticastIp { get; init; } = "239.254.127.63";

    /// <summary>switch.wevent.key: captured distinct from unifi.key; defaults to DeviceAuthKey (inferred).</summary>
    public string? WeventKey { get; init; }

    // --- site/system ---
    public required string Timezone { get; init; }
    public IReadOnlyList<ProvisionUser> Users { get; init; } = [];

    /// <summary>VLAN networks of the site (the corporate/LAN "VLAN 1" is implicit).</summary>
    public IReadOnlyList<Network> Networks { get; init; } = [];

    /// <summary>Enabled SSIDs of the site (APs only).</summary>
    public IReadOnlyList<WifiNetwork> WifiNetworks { get; init; } = [];

    /// <summary>Named site profiles used to resolve per-port intent.</summary>
    public IReadOnlyDictionary<string, PortIntent> PortProfiles { get; init; } =
        new Dictionary<string, PortIntent>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Port assignments and per-device overrides.</summary>
    public IReadOnlyList<DevicePortOverride> PortOverrides { get; init; } = [];

    /// <summary>Per-device network colors; null inherits the model defaults.</summary>
    public IReadOnlyList<DeviceEtherlightColor>? EtherlightNetworkColors { get; init; }

    // --- telemetry endpoints (syslog/netconsole sections) ---
    public string? SyslogIp { get; init; }
    public int SyslogPort { get; init; } = 5514;

    /// <summary>syslog.remote.encrypt + remote.key are captured as enabled; null key disables remote syslog.</summary>
    public string? SyslogEncryptionKey { get; init; }

    /// <summary>NTP servers; captured default is N.ubnt.pool.ntp.org for N=0..3.</summary>
    public IReadOnlyList<string> NtpServers { get; init; } =
        ["0.ubnt.pool.ntp.org", "1.ubnt.pool.ntp.org", "2.ubnt.pool.ntp.org", "3.ubnt.pool.ntp.org"];

    /// <summary>
    /// aaa.N.iapp_key per user SSID (captured-not-derived: the value is
    /// scrubbed in the fixtures; the line exists only on user SSIDs).
    /// </summary>
    public IReadOnlyDictionary<string, string> IappKeysBySsid { get; init; } =
        new Dictionary<string, string>();

    // --- AP mesh VAPs (element/uplink), not derivable from site intent ---
    public IReadOnlyList<MeshVapIntent> MeshVaps { get; init; } = [];

    /// <summary>Captured per-device AP intent; overrides site-wide AP rendering.</summary>
    public ApMigrationProfile? ApMigrationProfile { get; init; }
}
