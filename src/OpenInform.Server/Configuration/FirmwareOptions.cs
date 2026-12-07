namespace OpenInform.Server.Configuration;

/// <summary>
/// Firmware store and upgrade-stage deadlines (docs/firmware-upgrades.md).
/// Bound from the "Firmware" configuration section.
/// </summary>
public sealed class FirmwareOptions
{
    public const string SectionName = "Firmware";

    /// <summary>
    /// Root of the firmware store: images live at
    /// &lt;Root&gt;/&lt;rawModel&gt;/&lt;version&gt;/&lt;file&gt; and the
    /// operator-managed catalog at &lt;Root&gt;/firmware-catalog.json.
    /// </summary>
    public string Root { get; set; } = "firmware";

    /// <summary>Deadline for the FWDownloading stage (the captured 11 MB download took 39 s).</summary>
    public TimeSpan DownloadTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Deadline for the Writing stage (flash write + reboot + first inform).</summary>
    public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromMinutes(15);
}
