using OpenInform.Core.Config;
using OpenInform.Core.Inform;

namespace OpenInform.Core.Adoption;

/// <summary>
/// The adoption state machine of docs/protocol/05-adoption.md plus the
/// routine inform loop of 06-config-push.md. Given the device record and an
/// incoming inform, decides the response: noop, setparam mgmt_cfg (adoption /
/// key rotation), full config push, or reject. Transport-agnostic.
/// </summary>
public sealed class AdoptionStateMachine
{
    /// <summary>ADOPTING window opened by Adopt (seconds).</summary>
    public static readonly TimeSpan AdoptingWindow = TimeSpan.FromSeconds(120);

    /// <summary>Fallback inform interval for noop responses (seconds).</summary>
    public const int DefaultInterval = 10;

    /// <summary>Test-and-commit window for setparam pushes (seconds).</summary>
    public const int CfgTimeoutSeconds = 300;

    /// <summary>
    /// The Adopt click: sets adopt_manual and opens the 120 s ADOPTING window.
    /// Nothing is sent to the device; adoption completes on its next inform.
    /// </summary>
    public void BeginAdopt(DeviceRecord device, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.State = AdoptionState.Adopting;
        device.AdoptManual = true;
        device.AdoptingDeadline = now + AdoptingWindow;
    }

    /// <summary>
    /// The adoptable predicate: state == ADOPTING, adopt_manual set, and the
    /// 120 s window still open.
    /// </summary>
    public bool IsAdoptable(DeviceRecord device, DateTimeOffset now)
    {
        return device.State == AdoptionState.Adopting
            && device.AdoptManual
            && now <= device.AdoptingDeadline;
    }

    /// <summary>Decides the response to an incoming inform.</summary>
    public InformDecision Decide(DeviceRecord device, IncomingInform inform, SiteIntent site, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(inform);
        ArgumentNullException.ThrowIfNull(site);

        device.DeviceInformAuthKey = inform.AuthKeyUsed;

        if (inform.UsedDefaultKey)
        {
            return HandleDefaultKeyInform(device, site, now);
        }

        if (device.State == AdoptionState.Adopting
            && device.DesiredAuthKey is not null
            && string.Equals(inform.AuthKeyUsed, device.DesiredAuthKey, StringComparison.Ordinal))
        {
            // Re-inform with the new authkey: adoption completes.
            device.State = AdoptionState.Adopted;
            device.AdoptionCompleted = true;
        }

        return HandleRoutineInform(device, inform, site);
    }

    private InformDecision HandleDefaultKeyInform(DeviceRecord device, SiteIntent site, DateTimeOffset now)
    {
        if (!IsAdoptable(device, now))
        {
            // "used default key in {} state, reject it!" -> HTTP 404.
            device.State = AdoptionState.InformError;
            device.UsedDefaultKey = true;
            return new InformDecision.Reject(404, "Device used default key and is not adoptable");
        }

        // Adoption step 3: generate a new per-device authkey and deliver it in
        // the mgmt_cfg of a setparam response, with a fresh cfgversion.
        var newAuthKey = InformCrypto.GenerateAuthKey();
        device.AuthKeys.Insert(0, newAuthKey);
        device.DesiredAuthKey = newAuthKey;

        var cfgVersion = CfgVersion.Generate();
        device.ExpectedCfgVersion = cfgVersion;

        var mgmtCfg = BuildMgmtCfg(device, site, cfgVersion, includeAuthKey: true).Build();
        return new InformDecision.SetParam(cfgVersion, mgmtCfg);
    }

    private InformDecision HandleRoutineInform(DeviceRecord device, IncomingInform inform, SiteIntent site)
    {
        // Key rotation/resync: the device used a key other than the desired
        // one, so re-deliver the desired key in a fresh mgmt_cfg.
        bool keyOutOfSync = device.DesiredAuthKey is not null
            && !string.Equals(inform.AuthKeyUsed, device.DesiredAuthKey, StringComparison.Ordinal);

        if (!CfgVersion.IsMatch(inform.ReportedCfgVersion, device.ExpectedCfgVersion))
        {
            if (device.ProvisionAckInFlight)
            {
                // The push this mismatch refers to is still being applied;
                // wait for the device to catch up and report its cfgversion.
                return new InformDecision.Noop(DefaultInterval);
            }

            // "[cfgversion] provisioning: cur[...], expected[...]"
            device.KnownCfgVersion = inform.ReportedCfgVersion;
            var cfgVersion = CfgVersion.Generate();
            device.ExpectedCfgVersion = cfgVersion;
            var mgmtCfg = BuildMgmtCfg(device, site, cfgVersion, includeAuthKey: keyOutOfSync).Build();
            return new InformDecision.SetParam(
                cfgVersion,
                mgmtCfg,
                SystemCfgJson: device.SystemCfgJson,
                CfgTimeout: device.SystemCfgJson is not null ? CfgTimeoutSeconds : null);
        }

        if (keyOutOfSync)
        {
            var cfgVersion = device.ExpectedCfgVersion ?? CfgVersion.Generate();
            device.ExpectedCfgVersion = cfgVersion;
            var mgmtCfg = BuildMgmtCfg(device, site, cfgVersion, includeAuthKey: true).Build();
            return new InformDecision.SetParam(cfgVersion, mgmtCfg);
        }

        // Match: resync known_cfgversion and answer noop.
        device.KnownCfgVersion = inform.ReportedCfgVersion;
        return new InformDecision.Noop(DefaultInterval);
    }

    private static MgmtCfg BuildMgmtCfg(DeviceRecord device, SiteIntent site, string cfgVersion, bool includeAuthKey)
    {
        return new MgmtCfg
        {
            CfgVersion = cfgVersion,
            SelfrunGuestMode = site.SelfrunGuestMode,
            LedEnabled = site.LedEnabled,
            StunUrl = site.StunUrl,
            MgmtUrl = site.MgmtUrl,
            IsSetupCompleted = site.IsSetupCompleted,
            AuthKey = includeAuthKey ? device.DesiredAuthKey : null,
            InformUrl = site.InformUrl,
        };
    }
}
