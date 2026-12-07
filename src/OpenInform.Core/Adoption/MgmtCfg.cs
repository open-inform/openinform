using System.Text;

namespace OpenInform.Core.Adoption;

/// <summary>
/// Builds the mgmt_cfg payload: a key=value string, one "key=value\n" line
/// per field, in the order emitted by the generator
/// (docs/protocol/05-adoption.md).
/// </summary>
public sealed class MgmtCfg
{
    /// <summary>Default capability set: "notif,notif-assoc-stat".</summary>
    public const string DefaultCapability = "notif,notif-assoc-stat";

    public string Capability { get; set; } = DefaultCapability;

    public string? SelfrunGuestMode { get; set; }

    /// <summary>The fresh random 16-hex cfgversion for this push.</summary>
    public required string CfgVersion { get; set; }

    public bool? LedEnabled { get; set; }

    public string? StunUrl { get; set; }

    public string? MgmtUrl { get; set; }

    /// <summary>UDM devices only.</summary>
    public bool? IsSetupCompleted { get; set; }

    /// <summary>
    /// New per-device authkey; emitted only when it differs from the key the
    /// device is currently using (x_inform_authkey).
    /// </summary>
    public string? AuthKey { get; set; }

    /// <summary>Where the device must inform from now on.</summary>
    public string? InformUrl { get; set; }

    /// <summary>Requests GCM inform encryption.</summary>
    public bool UseAesGcm { get; set; } = true;

    public bool ReportCrash { get; set; } = true;

    /// <summary>Serializes to the key=value line format, trailing newline per line.</summary>
    public string Build()
    {
        var sb = new StringBuilder(1024);
        Append(sb, "capability", Capability);
        if (SelfrunGuestMode is not null)
            Append(sb, "selfrun_guest_mode", SelfrunGuestMode);
        Append(sb, "cfgversion", CfgVersion);
        if (LedEnabled is { } led)
            Append(sb, "led_enabled", led ? "true" : "false");
        if (StunUrl is not null)
            Append(sb, "stun_url", StunUrl);
        if (MgmtUrl is not null)
            Append(sb, "mgmt_url", MgmtUrl);
        if (IsSetupCompleted is { } setup)
            Append(sb, "is_setup_completed", setup ? "true" : "false");
        if (AuthKey is not null)
            Append(sb, "authkey", AuthKey);
        if (InformUrl is not null)
            Append(sb, "inform_url", InformUrl);
        if (UseAesGcm)
            Append(sb, "use_aes_gcm", "true");
        if (ReportCrash)
            Append(sb, "report_crash", "true");
        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string key, string value)
    {
        sb.Append(key).Append('=').Append(value).Append('\n');
    }
}
