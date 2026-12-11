using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Core.Adoption;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;
using OpenInform.Server.Security;
using OpenInform.Server.Services.SshHardening;

namespace OpenInform.Server.Services;

/// <summary>
/// Computes the intended provision payload for a device (system_cfg, plus the
/// separate switchport section on fastapply switches) and tracks drift
/// against what the device has acknowledged. Drift lives on the device row:
/// ProvisionPending means "we owe this device a setparam",
/// ProvisionAckPending means we are waiting for the device to inform back
/// with the cfgversion in CfgVersion.
/// </summary>
public sealed class ProvisionService(
    OpenInformDbContext db,
    IOptions<OpenInformOptions> options,
    ControllerIdentityService identity,
    ISshProvisioningPolicy sshPolicy,
    ISecretProtector secretProtector,
    ILogger<ProvisionService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Captured on the two fastapply switches; the U7-Pro-XG-B capture
    /// carries the plain default instead, so this is keyed off profile kind.
    /// </summary>
    public const string FastapplyCapability = "notif,fastapply-bg,notif-assoc-stat";

    /// <summary>
    /// Recomputes the intended system_cfg for the device from the current site
    /// intent and marks it for a provision push on its next inform. Models
    /// without a captured profile are skipped (nothing is invented).
    /// </summary>
    public async Task RecomputeAsync(Device device, CancellationToken ct = default)
    {
        if ((await sshPolicy.EvaluateAsync(device.Id, ct)).PreserveHardenedSsh)
        {
            device.LastPushedSystemCfg = null;
            device.ProvisionPending = false;
            device.ProvisionAckPending = false;
            return;
        }

        var push = await BuildIntendedPushAsync(device, ct);
        if (push is null)
        {
            device.LastPushedSystemCfg = null;
            device.ProvisionPending = false;
            return;
        }

        // Note: the cfgversion is NOT minted here and must not be. The
        // adoption state machine reads "reported == stored cfgversion" as
        // "adoption setparam already applied"; minting early would fake that
        // agreement before the push ever went out. BuildPushDecision and the
        // adoption setparam mint at send time instead.
        device.LastPushedSystemCfg = JsonSerializer.Serialize(push, JsonOptions);
        // Fresh intent supersedes any in-flight ack from an older push.
        device.ProvisionAckPending = false;
        device.ProvisionPending = true;
    }

    /// <summary>
    /// Renders the intended config for the device WITHOUT touching its state:
    /// the "what would we push" preview behind the config viewer, and the
    /// body of RecomputeAsync. Null when the device has no site or its model
    /// has no captured profile.
    /// </summary>
    public async Task<ProvisionPush?> BuildIntendedPushAsync(Device device, CancellationToken ct = default)
    {
        if ((await sshPolicy.EvaluateAsync(device.Id, ct)).PreserveHardenedSsh)
            return null;

        var site = await db.Sites
            .Include(s => s.Networks)
            .Include(s => s.WifiNetworks)
            .FirstOrDefaultAsync(s => s.Id == device.SiteId, ct);
        if (site is null)
        {
            logger.LogWarning("Device {Mac} has no site; skipping provision recompute", device.MAC);
            return null;
        }

        var uplink = await db.DeviceUplinks
            .SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);

        var users = await db.AdminUsers.AsNoTracking()
            .Where(u => u.PasswordHashCrypt != null)
            .OrderBy(u => u.Id)
            .Select(u => new ProvisionUser(u.Username, u.PasswordHashCrypt!))
            .ToListAsync(ct);

        var profiles = await db.PortProfiles.AsNoTracking()
            .Where(p => p.SiteId == device.SiteId)
            .ToListAsync(ct);
        var ctx = new ProvisionContext
        {
            // The unifi.* header mirrors the capture shapes (doc 11):
            // controller/site anonymous ids are uuids, reporterid repeats
            // the controller id, siteid is 24 hex (Mongo ObjectId shape).
            ControllerVersion = options.Value.AdvertisedVersion,
            AnonymousControllerId = options.Value.ControllerUuid,
            AnonymousSiteId = await identity.GetSiteAnonymousIdAsync(site.Id, ct),
            ReporterId = options.Value.ControllerUuid,
            SiteIdHex = await identity.GetSiteObjectIdAsync(site.Id, ct),
            // unifi.key is the device's own inform authkey; the persisted
            // identity key fills in for devices that have none, so the line
            // is never empty. wevent.key falls back to the same value
            // (captured identical to unifi.key).
            DeviceAuthKey = device.AuthkeyHex ?? await identity.GetIdentityKeyAsync(ct),
            Timezone = "EST5EDT,M3.2.0,M11.1.0", // captured-not-derived default
            Users = users,
            Networks = site.Networks,
            WifiNetworks = site.WifiNetworks,
            PortProfiles = profiles.ToDictionary(
                p => p.Name,
                PortIntentMapper.ToIntent,
                StringComparer.OrdinalIgnoreCase),
            PortOverrides = PortIntentMapper.ParseOverrides(device.PortOverridesJson),
            EtherlightNetworkColors = DeviceIntentMapper.ParseEtherlightColors(device.EtherlightNetworkColorsJson),
            ApMigrationProfile = device.ProtectedApMigrationProfile is null
                ? null
                : JsonSerializer.Deserialize<ApMigrationProfile>(
                    secretProtector.Unprotect(device.ProtectedApMigrationProfile), JsonOptions),
            SyslogIp = ControllerHost(uplink?.InformUrl ?? options.Value.InformUrl),
            SyslogEncryptionKey = device.AuthkeyHex, // scrubbed in fixtures; placeholder
            MobileBroadband = uplink is null ? null : new MobileBroadbandIntent
            {
                Mode = uplink.DesiredMode,
                FailoverTunnelAddress = uplink.FailoverTunnelAddress,
                FailoverTunnelNetmask = uplink.FailoverTunnelNetmask,
                Apn = uplink.Apn,
                Iccid = uplink.Iccid,
                AuthType = uplink.AuthType,
                PdpType = uplink.PdpType,
                Username = uplink.Username,
                Password = uplink.Password,
                Roaming = uplink.Roaming,
            },
        };

        var result = SystemCfgBuilder.Build(device, ctx);
        if (result is null)
        {
            logger.LogWarning("No provision profile for model {Model} (device {Mac}); skipping", device.Model, device.MAC);
            return null;
        }

        return new ProvisionPush(result.SystemCfg, result.SwitchportCfg);
    }

    /// <summary>
    /// Queues a one-shot push of operator-supplied config text (the config
    /// viewer's "push once"). Nothing about the intended config changes: the
    /// next RecomputeAsync regenerates from site intent and overwrites this.
    /// </summary>
    public void QueueCustomPush(Device device, string systemCfg, string? switchportCfg)
    {
        device.LastPushedSystemCfg = JsonSerializer.Serialize(new ProvisionPush(systemCfg, switchportCfg), JsonOptions);
        device.ProvisionAckPending = false;
        device.ProvisionPending = true;
    }

    /// <summary>Basic shape check for hand-edited config text: every non-empty, non-comment line must be key=value.</summary>
    public static bool IsWellFormedCfgText(string? text) =>
        text is not null && text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(line => line.StartsWith('#') || line.Contains('='));

    /// <summary>
    /// Turns a pending push into the setparam decision for the device's next
    /// inform, minting the cfgversion the device must ack. Returns null when
    /// the device is in sync - and while a previous push's ack is still in
    /// flight: real devices apply asynchronously and report the pushed
    /// cfgversion an inform or two late, so re-minting on every inform would
    /// keep the reported value forever one behind and the push loop would
    /// never converge (observed on hardware 2026-09-21).
    /// </summary>
    public InformDecision.SetParam? BuildPushDecision(Device device, string? informUrl = null)
    {
        if (!device.ProvisionPending || device.ProvisionAckPending || device.LastPushedSystemCfg is null)
            return null;

        var push = JsonSerializer.Deserialize<ProvisionPush>(device.LastPushedSystemCfg, JsonOptions);
        if (push is null)
            return null;

        var cfgVersion = CfgVersion.Generate();
        device.CfgVersion = cfgVersion;
        device.ProvisionAckPending = true;

        var profile = DeviceModelProfile.ForModel(device.ModelDisplay) ?? DeviceModelProfile.ForModel(device.Model);
        var mgmtCfg = new MgmtCfg
        {
            CfgVersion = cfgVersion,
            Capability = profile?.Kind == DeviceModelKind.SwitchFastapply
                ? FastapplyCapability
                : MgmtCfg.DefaultCapability,
            SelfrunGuestMode = "pass", // captured provision-time mgmt_cfg
            LedEnabled = true,
            StunUrl = options.Value.StunUrl,
            MgmtUrl = options.Value.MgmtUrl,
            InformUrl = informUrl ?? options.Value.InformUrl,
        }.Build();

        return new InformDecision.SetParam(
            cfgVersion,
            mgmtCfg,
            SystemCfgJson: JsonSerializer.Serialize(push.SystemCfg),
            CfgTimeout: AdoptionStateMachine.CfgTimeoutSeconds,
            SwitchportCfgJson: push.SwitchportCfg is null ? null : JsonSerializer.Serialize(push.SwitchportCfg));
    }

    /// <summary>
    /// Records the cfgversion the device just reported. When it matches the
    /// version of the push we are waiting on, both sides are in sync again.
    /// </summary>
    public bool Acknowledge(Device device, string? reportedCfgVersion)
    {
        if (!device.ProvisionAckPending
            || reportedCfgVersion is null
            || device.CfgVersion != reportedCfgVersion)
        {
            return false;
        }

        device.ProvisionAckPending = false;
        device.ProvisionPending = false;
        return true;
    }

    private static string ControllerHost(string? informUrl)
    {
        return Uri.TryCreate(informUrl, UriKind.Absolute, out var uri) ? uri.Host : informUrl ?? "";
    }


    /// <summary>The payload owed to a device, stored as JSON on the row.</summary>
    public sealed record ProvisionPush(string SystemCfg, string? SwitchportCfg);
}
