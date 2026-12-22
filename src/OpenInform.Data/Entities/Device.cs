namespace OpenInform.Data.Entities;

public class Device
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public Site? Site { get; set; }

    // Normalized 12-hex-char MAC, no separators; unique across the controller.
    public string MAC { get; set; } = "";
    public string? Model { get; set; }
    public string? ModelDisplay { get; set; }
    public string? FirmwareVersion { get; set; }
    public string? IpAddress { get; set; }

    // Per-device inform authkey (x_authkey), 16 bytes as 32 hex chars.
    public string? AuthkeyHex { get; set; }

    // Opaque config cookie the device last applied (16 hex chars); see
    // docs/protocol/06-config-push.md.
    public string? CfgVersion { get; set; }

    public DeviceState State { get; set; } = DeviceState.Factory;
    public DateTime? AdoptedAt { get; set; }
    public DateTime? LastInformAt { get; set; }

    // Set by POST .../release: the next inform gets a setparam restoring the
    // factory authkey + default inform URL; when the device re-informs with
    // the factory key the row is deleted.
    public DateTime? ReleasePendingAt { get; set; }

    // Optional release target ("move to UniFi"): the inform URL the release
    // setparam carries instead of the factory default.
    public string? ReleaseInformUrl { get; set; }

    // A migration changes only the inform URL; the current device key is preserved.
    public bool ReleasePreserveAuthkey { get; set; }

    // Raw JSON body of the most recent inform, for debugging and capture fixtures.
    public string? LastInformJson { get; set; }

    public string? Name { get; set; }

    // How per-port config is delivered; see OpenInform.Core.Config.ProvisionModes.
    // Captured fastapply switches (USW-Aggregation, USW-Pro-Max-24) receive port
    // VLANs via a separate "switchport" section, never as system_cfg keys.
    public string ProvisionMode { get; set; } = "fastapply";

    // Per-port VLAN, physical-port, and optional named-profile overrides.
    public string? PortOverridesJson { get; set; }

    // Null inherits model colors; an empty list disables network-color entries.
    public string? EtherlightNetworkColorsJson { get; set; }

    // Encrypted per-device AP migration intent; never returned by the device API.
    public string? ProtectedApMigrationProfile { get; set; }

    // Provision drift tracking (docs/protocol/06-config-push.md):
    // ProvisionPending = a push is queued (adopt / admin re-push);
    // ProvisionAckPending = a push went out and the device has not yet
    // informed back with the new cfgversion.
    public bool ProvisionPending { get; set; }
    public bool ProvisionAckPending { get; set; }

    // The exact system_cfg we last pushed; re-sent verbatim on resync.
    public string? LastPushedSystemCfg { get; set; }
}
