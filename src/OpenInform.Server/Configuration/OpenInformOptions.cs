namespace OpenInform.Server.Configuration;

/// <summary>
/// Controller identity and the endpoints handed to devices in mgmt_cfg
/// (docs/protocol/05-adoption.md). Bound from the
/// "OpenInform" configuration section.
/// </summary>
public sealed class OpenInformOptions
{
    public const string SectionName = "OpenInform";

    /// <summary>Controller UUID returned by /ident. Pin it per installation.</summary>
    public string ControllerUuid { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Controller version advertised to devices in system_cfg unifi.version.
    /// Firmware gates features and upgrade paths on this string. This is not
    /// the OpenInform version reported by ServerInfo.Version on /status.
    /// </summary>
    public string AdvertisedVersion { get; set; } = "10.6.106";

    /// <summary>
    /// Identity key pushed as unifi.key / switch.wevent.key to devices that
    /// have no per-device authkey (32 hex chars, matching the fixtures).
    /// When null the server mints a random key on first use and persists it
    /// in the Settings table, keeping it stable across restarts.
    /// </summary>
    public string? IdentityKey { get; set; }

    /// <summary>Where adopted devices must inform from now on (mgmt_cfg inform_url).</summary>
    public string? InformUrl { get; set; }

    /// <summary>STUN server for NAT handling (mgmt_cfg stun_url).</summary>
    public string? StunUrl { get; set; }

    /// <summary>Management URL (mgmt_cfg mgmt_url).</summary>
    public string? MgmtUrl { get; set; }

    public DiscoveryOptions Discovery { get; set; } = new();
}

/// <summary>Settings for the UBNT discovery responder (UDP 10001, docs/protocol/02-discovery.md).</summary>
public sealed class DiscoveryOptions
{
    public bool Enabled { get; set; } = true;

    public int Port { get; set; } = 10001;

    /// <summary>
    /// MAC advertised in the discovery reply, any separator format. When null
    /// the MAC of the first up non-loopback interface is used.
    /// </summary>
    public string? Mac { get; set; }

    /// <summary>Model string advertised in the discovery reply.</summary>
    public string Model { get; set; } = "OpenInform Controller";

    /// <summary>Name/hostname advertised in the discovery reply; defaults to the machine name.</summary>
    public string? Name { get; set; }

    /// <summary>Firmware string advertised in the discovery reply; defaults to the server version.</summary>
    public string? FirmwareVersion { get; set; }
}
