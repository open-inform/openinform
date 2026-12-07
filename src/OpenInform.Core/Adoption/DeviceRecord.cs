namespace OpenInform.Core.Adoption;

/// <summary>
/// The controller-side per-device state the inform loop needs: adopt flags,
/// authkeys, and the cfgversion pair (docs/protocol/05-adoption.md and
/// 06-config-push.md, "Minimal compatible behavior").
/// </summary>
public sealed class DeviceRecord
{
    public DeviceRecord(string mac)
    {
        Mac = mac ?? throw new ArgumentNullException(nameof(mac));
    }

    /// <summary>Device MAC, lowercase hex without separators (e.g. "aabbccddeeff").</summary>
    public string Mac { get; }

    public AdoptionState State { get; set; } = AdoptionState.Pending;

    /// <summary>Set when an admin (or autoadopt) clicked Adopt.</summary>
    public bool AdoptManual { get; set; }

    /// <summary>
    /// The "default" flag: recorded when a default-key inform was seen and
    /// rejected (device is factory / setdefault).
    /// </summary>
    public bool UsedDefaultKey { get; set; }

    public bool AdoptionCompleted { get; set; }

    /// <summary>End of the 120 s ADOPTING window opened by Adopt.</summary>
    public DateTimeOffset AdoptingDeadline { get; set; }

    /// <summary>
    /// Ordered authkeys (32-hex strings) tried for decrypt, newest first, so
    /// an in-flight rotation cannot strand the device. Empty means the device
    /// only knows the default key.
    /// </summary>
    public List<string> AuthKeys { get; } = [];

    /// <summary>The authkey (32-hex) the controller wants the device to use (x_authkey).</summary>
    public string? DesiredAuthKey { get; set; }

    /// <summary>The authkey (32-hex) the device actually used on its last inform (x_inform_authkey).</summary>
    public string? DeviceInformAuthKey { get; set; }

    /// <summary>cfgversion of the configuration the controller wants applied.</summary>
    public string? ExpectedCfgVersion { get; set; }

    /// <summary>
    /// A provision push's ack is still in flight (mapped from the DB row).
    /// While set, a reported/expected cfgversion mismatch means the device
    /// is still applying, so the machine waits instead of minting a fresh
    /// cfgversion - re-minting keeps the reported value one push behind
    /// forever (observed on hardware 2026-09-21).
    /// </summary>
    public bool ProvisionAckInFlight { get; set; }

    /// <summary>cfgversion the device last reported.</summary>
    public string? KnownCfgVersion { get; set; }

    /// <summary>
    /// The configuration blob pushed on cfgversion mismatch (system_cfg), as a
    /// raw JSON object string. Schema is per-model and opaque to the core.
    /// </summary>
    public string? SystemCfgJson { get; set; }
}
