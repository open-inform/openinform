namespace OpenInform.Unifi;

/// <summary>
/// One device as the co-located reference controller sees it, mapped
/// from its MongoDB device document. AuthkeyHex is the per-device inform
/// key (x_authkey) needed for a key-import move; it must never leave the
/// server (no list API may serialize it).
/// </summary>
public sealed record UnifiNeighborDevice(
    string Mac,
    string? Name,
    string? Model,
    string? ModelDisplay,
    string? Ip,
    string? FirmwareVersion,
    bool Adopted,
    DateTime? LastSeen,
    string? InformUrl,
    string? CfgVersion,
    string? AuthkeyHex,
    /// <summary>
    /// inform_ip: the address the device actually reaches the UniFi
    /// controller on (the box's per-island alias). On a multi-homed box
    /// this is the only repoint target guaranteed reachable for this
    /// device, so Move-here prefers it for the migrate URL.
    /// </summary>
    string? InformIp = null,
    int? State = null,
    string? MigrateInformUrl = null);
