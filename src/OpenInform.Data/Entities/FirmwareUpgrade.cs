namespace OpenInform.Data.Entities;

/// <summary>
/// One firmware upgrade run against a device (docs/firmware-upgrades.md).
/// States follow the device's inform_as_notif reports: Requested (trigger
/// queued for the next inform), Downloading (FWDownloading), Writing
/// (FWCheckOK: image verified, flash write and reboot follow), then the
/// terminal Done (device informed back on the target version) or Failed
/// (UpgradeError reason, or a stage timeout). The plan's verifying /
/// rebooting / confirming stages all look identical from the controller -
/// the device is silent - so they collapse into Writing.
/// </summary>
public class FirmwareUpgrade
{
    public int Id { get; set; }
    public int DeviceId { get; set; }
    public Device? Device { get; set; }

    public string TargetVersion { get; set; } = "";

    // Platform family the device's firmware images are filed under (e.g.
    // USWED36 for USM25G8/USM25G8P); NOT the model string. Devices do not
    // report it in informs, so it comes from the firmware catalog.
    public string RawModel { get; set; } = "";

    public string FileName { get; set; } = "";

    public FirmwareUpgradeState State { get; set; } = FirmwareUpgradeState.Requested;

    // UpgradeError reason (e.g. FirmwareDownloadFailed) plus curl/http codes,
    // or "timeout:<stage>" when a stage exceeded its deadline.
    public string? FailureReason { get; set; }

    public DateTime RequestedAt { get; set; }
    public DateTime StateEnteredAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public enum FirmwareUpgradeState
{
    Requested,
    Downloading,
    Writing,
    Done,
    Failed,
}
