using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Core.Adoption;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

/// <summary>
/// The firmware-upgrade state machine of docs/firmware-upgrades.md. An
/// upgrade is requested explicitly (admin API); the device's next inform
/// carries the "upgrade" response whose url points back at this controller's
/// /dl/firmware-cached/ tree on the inform host (the only address a
/// gateway-less island device can reach). Later informs report progress via
/// inform_as_notif payloads; completion is the device informing with the
/// target version after its reboot. Evaluation is inform-driven: deadlines
/// are checked whenever the service touches the device, which is every
/// inform (devices inform every 10-30 s).
/// </summary>
public sealed class FirmwareUpgradeService(
    OpenInformDbContext db,
    FirmwareCatalog catalog,
    IOptions<OpenInformOptions> options,
    IOptions<FirmwareOptions> firmwareOptions,
    ILogger<FirmwareUpgradeService> logger)
{
    public enum RequestError { None, NotAdopted, ProvisionUnacknowledged, UnknownImage, SiteBusy, AlreadyActive }

    /// <summary>
    /// Queues an upgrade for the device's next inform, with the plan's safety
    /// rails: device must be adopted, its last config push acked, no other
    /// active upgrade on the same site.
    /// </summary>
    public async Task<(RequestError Error, FirmwareUpgrade? Upgrade)> RequestAsync(
        Device device, string? version, CancellationToken ct)
    {
        if (device.AdoptedAt is null)
            return (RequestError.NotAdopted, null);
        if (device.ProvisionAckPending)
            return (RequestError.ProvisionUnacknowledged, null);

        var active = await ActiveForDeviceAsync(device.Id, ct);
        if (active is not null)
            return (RequestError.AlreadyActive, active);

        var siteBusy = await db.FirmwareUpgrades
            .Include(u => u.Device)
            .AnyAsync(u => u.Device!.SiteId == device.SiteId
                           && u.State != FirmwareUpgradeState.Done
                           && u.State != FirmwareUpgradeState.Failed, ct);
        if (siteBusy)
            return (RequestError.SiteBusy, null);

        var image = catalog.Resolve(device.ModelDisplay, device.Model, version);
        if (image is null)
            return (RequestError.UnknownImage, null);

        var now = DateTime.UtcNow;
        var upgrade = new FirmwareUpgrade
        {
            DeviceId = device.Id,
            TargetVersion = image.Version,
            RawModel = image.RawModel,
            FileName = image.FileName,
            State = FirmwareUpgradeState.Requested,
            RequestedAt = now,
            StateEnteredAt = now,
        };
        db.FirmwareUpgrades.Add(upgrade);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("dev[{Mac}] firmware upgrade to {Version} requested ({RawModel}/{File})",
            device.MAC, image.Version, image.RawModel, image.FileName);
        return (RequestError.None, upgrade);
    }

    /// <summary>
    /// Turns a requested upgrade into the inform response. The url host is
    /// the connection's local address when known - the interface the device
    /// reached us on is the only address guaranteed reachable from a
    /// gateway-less island device, and a multi-homed box (one island per
    /// interface) cannot serve every device from the single configured
    /// inform URL. Falls back to the configured inform URL's host - never
    /// the controller's primary address; the observed neighbor controller's
    /// first attempt failed exactly that way on the island (curl_rc=28674).
    /// Returns null when no upgrade is due.
    /// </summary>
    public async Task<InformDecision.Upgrade?> BuildUpgradeDecisionAsync(
        Device device, CancellationToken ct, string? localAuthority = null)
    {
        var upgrade = await ActiveForDeviceAsync(device.Id, ct);
        if (upgrade is null || upgrade.State != FirmwareUpgradeState.Requested)
            return null;

        var catalogImage = catalog.Find(upgrade.RawModel, upgrade.TargetVersion, upgrade.FileName);
        var url = DownloadUrl(upgrade, localAuthority);

        logger.LogInformation("dev[{Mac}] firmware upgrade, upgrade_url='{Url}', version='{Version}'",
            device.MAC, url, upgrade.TargetVersion);
        return new InformDecision.Upgrade(
            upgrade.TargetVersion,
            url,
            Md5Sum: catalogImage?.Md5,
            Sha256Sum: catalogImage?.Sha256);
    }

    /// <summary>
    /// Completion detection, called on every inform after identity is
    /// applied: an upgrade that reached Writing whose device now reports the
    /// target version is Done (config and adoption survive the flash;
    /// observed 2026-09-21). The Writing gate is what keeps a same-version
    /// reflash alive: without it the first inform after the request would
    /// match the target immediately and close the run before the trigger
    /// ever went out.
    /// </summary>
    public async Task ObserveInformAsync(Device device, CancellationToken ct)
    {
        var upgrade = await ActiveForDeviceAsync(device.Id, ct);
        if (upgrade is null)
            return;

        if (upgrade.State == FirmwareUpgradeState.Writing
            && device.FirmwareVersion == upgrade.TargetVersion)
        {
            Transition(upgrade, FirmwareUpgradeState.Done);
            logger.LogInformation("dev[{Mac}] firmware upgrade to {Version} completed",
                device.MAC, upgrade.TargetVersion);
        }
        else
        {
            CheckDeadline(device, upgrade);
        }
    }

    /// <summary>
    /// Routes an inform_as_notif payload into the state machine
    /// (FWDownloading -> Downloading, FWCheckOK -> Writing,
    /// UpgradeError -> Failed with the device's reason and curl/http codes).
    /// </summary>
    public async Task HandleNotificationAsync(Device device, InformNotification notif, CancellationToken ct)
    {
        if (notif.Reason == "trace" && notif.TraceJson is not null)
        {
            logger.LogInformation("dev[{Mac}] trace: {Trace}", device.MAC, notif.TraceJson);
            return;
        }

        if (notif.Reason != "event" || notif.UpType is null)
        {
            logger.LogDebug("dev[{Mac}] notif {Reason} ignored", device.MAC, notif.Reason);
            return;
        }

        var upgrade = await ActiveForDeviceAsync(device.Id, ct);
        if (upgrade is null)
        {
            logger.LogDebug("dev[{Mac}] upgrade notif without an active upgrade: {UpType} {UpStage}",
                device.MAC, notif.UpType, notif.UpStage);
            return;
        }

        switch (notif.UpType)
        {
            case "UpgradeReady" when notif.UpStage == "FWDownloading":
                if (upgrade.State == FirmwareUpgradeState.Requested)
                    Transition(upgrade, FirmwareUpgradeState.Downloading);
                break;

            case "UpgradeReady" when notif.UpStage == "FWCheckOK":
                if (upgrade.State is FirmwareUpgradeState.Requested or FirmwareUpgradeState.Downloading)
                    Transition(upgrade, FirmwareUpgradeState.Writing);
                break;

            case "UpgradeError":
                upgrade.FailureReason = notif.FailureReason is null
                    ? "unknown"
                    : notif.CurlRc is not null || notif.HttpRc is not null
                        ? $"{notif.FailureReason} (curl_rc={notif.CurlRc}, http_rc={notif.HttpRc})"
                        : notif.FailureReason;
                Transition(upgrade, FirmwareUpgradeState.Failed);
                logger.LogWarning("dev[{Mac}] firmware upgrade failed: {Reason}", device.MAC, upgrade.FailureReason);
                break;

            default:
                logger.LogDebug("dev[{Mac}] upgrade notif stage logged only: {UpType} {UpStage}",
                    device.MAC, notif.UpType, notif.UpStage);
                break;
        }
    }

    /// <summary>The device's most recent upgrade, for the status API.</summary>
    public Task<FirmwareUpgrade?> LatestForDeviceAsync(int deviceId, CancellationToken ct)
    {
        return db.FirmwareUpgrades.AsNoTracking()
            .Where(u => u.DeviceId == deviceId)
            .OrderByDescending(u => u.Id)
            .FirstOrDefaultAsync(ct);
    }

    private async Task<FirmwareUpgrade?> ActiveForDeviceAsync(int deviceId, CancellationToken ct)
    {
        return await db.FirmwareUpgrades
            .Where(u => u.DeviceId == deviceId
                        && u.State != FirmwareUpgradeState.Done
                        && u.State != FirmwareUpgradeState.Failed)
            .OrderByDescending(u => u.Id)
            .FirstOrDefaultAsync(ct);
    }

    private void CheckDeadline(Device device, FirmwareUpgrade upgrade)
    {
        var timeout = upgrade.State switch
        {
            FirmwareUpgradeState.Downloading => firmwareOptions.Value.DownloadTimeout,
            FirmwareUpgradeState.Writing => firmwareOptions.Value.WriteTimeout,
            _ => (TimeSpan?)null,
        };
        if (timeout is null || DateTime.UtcNow - upgrade.StateEnteredAt <= timeout.Value)
            return;

        upgrade.FailureReason = $"timeout:{upgrade.State}";
        Transition(upgrade, FirmwareUpgradeState.Failed);
        logger.LogWarning("dev[{Mac}] firmware upgrade to {Version} timed out in {State}",
            device.MAC, upgrade.TargetVersion, upgrade.State);
    }

    private void Transition(FirmwareUpgrade upgrade, FirmwareUpgradeState next)
    {
        upgrade.State = next;
        upgrade.StateEnteredAt = DateTime.UtcNow;
        if (next is FirmwareUpgradeState.Done or FirmwareUpgradeState.Failed)
            upgrade.CompletedAt = upgrade.StateEnteredAt;
    }

    private string DownloadUrl(FirmwareUpgrade upgrade, string? localAuthority)
    {
        var authority = localAuthority;
        if (authority is null)
        {
            var informUrl = options.Value.InformUrl ?? "";
            authority = Uri.TryCreate(informUrl, UriKind.Absolute, out var uri)
                ? uri.Authority
                : informUrl;
        }
        return $"http://{authority}/dl/firmware-cached/{upgrade.RawModel}/{upgrade.TargetVersion}/{upgrade.FileName}";
    }
}
