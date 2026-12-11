using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Core.Adoption;
using OpenInform.Core.Config;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

/// <summary>The outcome of processing one inform: an HTTP status and, on success, the binary response body.</summary>
public sealed record InformResult(int HttpStatus, string? ContentType = null, byte[]? Body = null);

/// <summary>
/// The /inform pipeline of docs/protocol/03-inform-envelope.md: parse
/// the envelope, select the authkey per 04-encryption.md, decode the payload,
/// then drive the adoption state machine of 05-adoption.md and encrypt its
/// decision back. Protocol failures are thrown as
/// <see cref="InformProtocolException"/> and mapped to HTTP by the endpoint.
/// </summary>
public sealed class InformService(
    OpenInformDbContext db,
    IOptions<OpenInformOptions> options,
    AdoptionIntentStore intents,
    AdoptionStateMachine stateMachine,
    ProvisionService provision,
    UplinkService uplinks,
    FirmwareUpgradeService upgrades,
    RuntimeSettings settings,
    ILogger<InformService> logger)
{
    public async Task<InformResult> ProcessAsync(byte[] body, CancellationToken ct, string? localAuthority = null)
    {
        var envelope = InformEnvelope.Parse(body);
        var mac = MacAddress.FromBytes(envelope.HwAddr);

        if (!envelope.IsEncrypted)
            throw new InformProtocolException("Unencrypted payload is not allowed");

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == mac, ct);

        // Key selection per 04-encryption.md: the record's authkey first, the
        // default (factory) key as fallback; all fail -> HTTP 400.
        var candidates = new List<string>(2);
        if (device?.AuthkeyHex is { } storedKey)
            candidates.Add(storedKey);
        candidates.Add(InformCrypto.DefaultAuthKey);

        byte[]? payload = null;
        string? authKeyUsed = null;
        foreach (var candidate in candidates)
        {
            try
            {
                var decoded = InformPayloadCodec.Decode(envelope, InformCrypto.ParseAuthKey(candidate));
                // A wrong CBC key slips through DecryptCbc's NoPadding tolerance
                // as garbled JSON, so the payload must validate before the key
                // is accepted.
                using var jsonCheck = InformPayloadCodec.ParseJson(decoded);
                payload = decoded;
                authKeyUsed = candidate;
                break;
            }
            catch (InformProtocolException ex) when (ex.Message is "Unable to decrypt inform" or "invalid JSON"
                                                     || ex.Message.StartsWith("decompress failed", StringComparison.Ordinal))
            {
                // Wrong key: garbage from CBC NoPadding fails at inflate or JSON; try the next candidate.
            }
        }

        if (payload is null || authKeyUsed is null)
        {
            logger.LogWarning("dev[{Mac}] unable to decrypt inform", mac);
            throw new InformProtocolException("Unable to decrypt inform");
        }

        var usedDefaultKey = authKeyUsed == InformCrypto.DefaultAuthKey;

        // Unknown device that proves knowledge of the factory key: create the
        // pending record (doc 05, step 1). Saved immediately so it survives
        // any later failure of this same inform.
        if (device is null)
        {
            var site = await GetOrCreateDefaultSiteAsync(ct);
            device = new Device { MAC = mac, State = DeviceState.Pending, Site = site };
            db.Devices.Add(device);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("dev[{Mac}] first inform, pending device record created", mac);
        }

        // Only a factory-key release removes the record on re-inform;
        // a key-preserving migration keeps its recovery state.
        if (usedDefaultKey && device.ReleasePendingAt is not null && !device.ReleasePreserveAuthkey)
        {
            db.Devices.Remove(device);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("dev[{Mac}] release confirmed - device record removed", mac);
            return new InformResult(StatusCodes.Status404NotFound);
        }

        // Auto-adopt (Settings toggle, default off): a factory-key inform
        // from a pending device mirrors the Adopt click - ADOPTING window,
        // Adopting state, initial push queued (Recompute also fills the
        // expected cfgversion the state machine requires for adoptability).
        if (usedDefaultKey && device.State == DeviceState.Pending
            && await settings.GetBoolAsync(RuntimeSettings.AutoadoptKey, ct))
        {
            intents.BeginAdopt(mac, AdoptionStateMachine.AdoptingWindow);
            device.State = DeviceState.Adopting;
            await provision.RecomputeAsync(device, ct);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("dev[{Mac}] auto-adopt: ADOPTING window opened", mac);
        }

        // Key-imported pending (move-in from the UniFi neighbor or a manual
        // seed): a non-factory authkey on a pending row only exists because
        // an operator moved the device here, so its arrival IS the adopt
        // intent - the ADOPTING window lets the state machine complete the
        // adoption by key match, and the queued push goes out right behind.
        if (!usedDefaultKey && device.State == DeviceState.Pending && device.AuthkeyHex is not null)
        {
            intents.BeginAdopt(mac, AdoptionStateMachine.AdoptingWindow);
            device.State = DeviceState.Adopting;
            await provision.RecomputeAsync(device, ct);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("dev[{Mac}] key-imported pending arrived - ADOPTING window opened", mac);
        }

        string? reportedCfgVersion;
        InformNotification? notif;
        using (var json = InformPayloadCodec.ParseJson(payload))
        {
            reportedCfgVersion =
                json.RootElement.TryGetProperty("cfgversion", out var cfg) && cfg.ValueKind == JsonValueKind.String
                    ? cfg.GetString()
                    : null;
            ApplyIdentity(json.RootElement, device);
            notif = InformNotification.Parse(json.RootElement);
        }

        var record = DeviceRecordMapper.ToRecord(device, intents);
        var inform = new IncomingInform
        {
            UsedDefaultKey = usedDefaultKey,
            AuthKeyUsed = authKeyUsed,
            ReportedCfgVersion = reportedCfgVersion,
        };
        // A device informing back with the cfgversion of our last push acks
        // it: the provision drift is closed.
        if (provision.Acknowledge(device, reportedCfgVersion))
            await uplinks.OnProvisionAcknowledgedAsync(device, ct);

        var informUrl = await uplinks.GetInformUrlAsync(device.Id, ct);
        var siteIntent = new SiteIntent
        {
            InformUrl = informUrl,
            StunUrl = options.Value.StunUrl,
            MgmtUrl = options.Value.MgmtUrl,
        };

        // Firmware-upgrade progress rides informs (docs/firmware-upgrades.md):
        // completion is the version change, stages come as inform_as_notif.
        await upgrades.ObserveInformAsync(device, ct);
        if (notif is not null)
            await upgrades.HandleNotificationAsync(device, notif, ct);

        var decision = stateMachine.Decide(record, inform, siteIntent, DateTimeOffset.UtcNow);

        var adoptionJustCompleted = record.AdoptionCompleted && device.AdoptedAt is null;
        var utcNow = DateTime.UtcNow;
        DeviceRecordMapper.ApplyToEntity(record, device, utcNow);
        device.LastInformAt = utcNow;
        device.LastInformJson = Encoding.UTF8.GetString(payload);
        await db.SaveChangesAsync(ct);

        // The adoption machine found nothing to do; a requested firmware
        // upgrade goes out first, then any provision push we owe (doc 06).
        if (decision is InformDecision.Noop && device.AdoptedAt is not null)
        {
            if (await upgrades.BuildUpgradeDecisionAsync(device, ct, localAuthority) is { } upgradeDecision)
            {
                decision = upgradeDecision;
            }
            else if (provision.BuildPushDecision(device, informUrl) is { } pushDecision)
            {
                decision = pushDecision;
                await db.SaveChangesAsync(ct);
                logger.LogInformation("dev[{Mac}] provision drift, pushing system_cfg (cfgversion {CfgVersion})",
                    mac, pushDecision.CfgVersion);
            }
        }

        // Repointing preempts routine decisions; migration preserves the
        // current key, while release restores the factory key.
        if (device.ReleasePendingAt is not null && decision is not InformDecision.Reject)
        {
            var releaseCfgVersion = CfgVersion.Generate();
            var releaseMgmtCfg = new MgmtCfg
            {
                CfgVersion = releaseCfgVersion,
                AuthKey = device.ReleasePreserveAuthkey ? null : InformCrypto.DefaultAuthKey,
                InformUrl = device.ReleaseInformUrl ?? "http://unifi:8080/inform",
                StunUrl = "stun://unifi:3478",
            }.Build();
            decision = new InformDecision.SetParam(releaseCfgVersion, releaseMgmtCfg);
            if (device.ReleasePreserveAuthkey)
                logger.LogInformation("dev[{Mac}] migrating to {InformUrl} - setparam preserves authkey", mac, device.ReleaseInformUrl);
            else
                logger.LogInformation("dev[{Mac}] releasing - setparam restores factory authkey", mac);
        }

        if (decision is InformDecision.Reject reject)
        {
            logger.LogInformation("dev[{Mac}] inform rejected ({Status}): {Reason}", mac, reject.HttpStatus, reject.Reason);
            return new InformResult(reject.HttpStatus);
        }

        if (adoptionJustCompleted)
        {
            intents.Clear(mac);
            logger.LogInformation("Device[{Mac}] adoption - completed", mac);
        }

        var responseJson = InformResponseSerializer.Serialize(decision);
        var response = InformCrypto.EncryptForResponse(envelope, InformCrypto.ParseAuthKey(authKeyUsed), responseJson);
        return new InformResult(StatusCodes.Status200OK, "application/x-binary", response.Serialize());
    }

    // The inform payload is the only source of device identity: model is the
    // board code (e.g. USL8A), model_display the marketing name the
    // DeviceModelProfile catalog keys on (inform fixtures, doc 11).
    private static void ApplyIdentity(JsonElement root, Device device)
    {
        if (root.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String)
            device.Model = model.GetString();
        if (root.TryGetProperty("model_display", out var display) && display.ValueKind == JsonValueKind.String)
            device.ModelDisplay = display.GetString();
        if (root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String)
            device.FirmwareVersion = version.GetString();
        if (root.TryGetProperty("ip", out var ip) && ip.ValueKind == JsonValueKind.String)
            device.IpAddress = ip.GetString();

        // The device-reported hostname seeds the name; a later rename through
        // the admin API wins and is never overwritten by informs.
        if (device.Name is null
            && root.TryGetProperty("hostname", out var hostname) && hostname.ValueKind == JsonValueKind.String)
        {
            device.Name = hostname.GetString();
        }
    }

    private Task<Site> GetOrCreateDefaultSiteAsync(CancellationToken ct)
        => DefaultSite.GetOrCreateAsync(db, ct);
}
