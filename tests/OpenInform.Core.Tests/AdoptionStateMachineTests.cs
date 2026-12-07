using OpenInform.Core.Adoption;
using OpenInform.Core.Config;
using OpenInform.Core.Inform;

namespace OpenInform.Core.Tests;

/// <summary>
/// The adoption state machine of docs/protocol/05-adoption.md and the
/// routine inform loop of 06-config-push.md.
/// </summary>
public class AdoptionStateMachineTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly SiteIntent Site = new()
    {
        StunUrl = "stun://controller.example:3478",
        MgmtUrl = "https://controller.example:8443",
        InformUrl = "http://controller.example:8080/inform",
        LedEnabled = true,
    };

    private static AdoptionStateMachine NewMachine() => new();

    private static IncomingInform DefaultKeyInform(string? cfgVersion = null) => new()
    {
        UsedDefaultKey = true,
        AuthKeyUsed = InformCrypto.DefaultAuthKey,
        ReportedCfgVersion = cfgVersion,
    };

    // --- state machine basics ---

    [Fact]
    public void NewDeviceRecord_StartsPending()
    {
        // The pending record is created from the first inform (doc 05, step 1).
        var device = new DeviceRecord("001122334455");
        Assert.Equal(AdoptionState.Pending, device.State);
        Assert.False(device.AdoptManual);
        Assert.False(device.UsedDefaultKey);
        Assert.False(device.AdoptionCompleted);
    }

    [Fact]
    public void BeginAdopt_OpensAdoptingWindowWithAdoptManual()
    {
        var sm = NewMachine();
        var device = new DeviceRecord("001122334455");

        sm.BeginAdopt(device, Now);

        Assert.Equal(AdoptionState.Adopting, device.State);
        Assert.True(device.AdoptManual);
        Assert.Equal(Now + TimeSpan.FromSeconds(120), device.AdoptingDeadline);
    }

    [Fact]
    public void IsAdoptable_TrueInsideWindow_FalseOutside()
    {
        var sm = NewMachine();
        var device = new DeviceRecord("001122334455");
        sm.BeginAdopt(device, Now);

        Assert.True(sm.IsAdoptable(device, Now));
        Assert.True(sm.IsAdoptable(device, Now.AddSeconds(119)));
        Assert.True(sm.IsAdoptable(device, Now.AddSeconds(120))); // deadline inclusive
        Assert.False(sm.IsAdoptable(device, Now.AddSeconds(121)));
    }

    // --- 404 path: default key, not adoptable ---

    [Fact]
    public void DefaultKeyInform_NotAdoptable_Rejected404_StateInformError()
    {
        var sm = NewMachine();
        var device = new DeviceRecord("001122334455"); // Pending, nobody clicked Adopt

        var decision = sm.Decide(device, DefaultKeyInform(), Site, Now);

        var reject = Assert.IsType<InformDecision.Reject>(decision);
        Assert.Equal(404, reject.HttpStatus);
        Assert.Equal(AdoptionState.InformError, device.State);
        Assert.True(device.UsedDefaultKey); // the "default" flag of doc 05
        Assert.Equal(InformCrypto.DefaultAuthKey, device.DeviceInformAuthKey);
    }

    [Fact]
    public void DefaultKeyInform_AfterAdoptingWindowExpired_Rejected404()
    {
        var sm = NewMachine();
        var device = new DeviceRecord("001122334455");
        sm.BeginAdopt(device, Now);

        var decision = sm.Decide(device, DefaultKeyInform(), Site, Now.AddSeconds(121));

        Assert.IsType<InformDecision.Reject>(decision);
        Assert.Equal(AdoptionState.InformError, device.State);
    }

    // --- adoption flow ---

    [Fact]
    public void DefaultKeyInform_WhileAdopting_AnswersSetParamWithMgmtCfg()
    {
        var sm = NewMachine();
        var device = new DeviceRecord("001122334455");
        sm.BeginAdopt(device, Now);

        var decision = sm.Decide(device, DefaultKeyInform(), Site, Now);

        var setParam = Assert.IsType<InformDecision.SetParam>(decision);

        // Fresh per-device authkey, recorded on the device.
        Assert.NotNull(device.DesiredAuthKey);
        Assert.Equal(32, device.DesiredAuthKey.Length);
        Assert.NotEqual(InformCrypto.DefaultAuthKey, device.DesiredAuthKey);
        Assert.Equal(device.DesiredAuthKey, device.AuthKeys[0]); // newest first

        // Fresh cfgversion, recorded as expected.
        Assert.NotNull(device.ExpectedCfgVersion);
        Assert.True(CfgVersion.IsValid(device.ExpectedCfgVersion));
        Assert.Equal(device.ExpectedCfgVersion, setParam.CfgVersion);

        // mgmt_cfg carries the new authkey, inform_url, stun_url and the fresh
        // cfgversion, with fields in the documented order (doc 05, section 4).
        string[] lines = setParam.MgmtCfg.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            [
                "capability=notif,notif-assoc-stat",
                $"cfgversion={device.ExpectedCfgVersion}",
                "led_enabled=true",
                "stun_url=stun://controller.example:3478",
                "mgmt_url=https://controller.example:8443",
                $"authkey={device.DesiredAuthKey}",
                "inform_url=http://controller.example:8080/inform",
                "use_aes_gcm=true",
                "report_crash=true",
            ],
            lines);

        // Adoption-only push: no system_cfg, no cfgtimeout.
        Assert.Null(setParam.SystemCfgJson);
        Assert.Null(setParam.CfgTimeout);
    }

    [Fact]
    public void FullAdoptionFlow_DefaultKeyThenNewKey_EndsAdoptedWithNoop()
    {
        var sm = NewMachine();
        var device = new DeviceRecord("001122334455");
        sm.BeginAdopt(device, Now);

        // Step 3: default-key inform while ADOPTING -> setparam + mgmt_cfg.
        var adoptDecision = Assert.IsType<InformDecision.SetParam>(
            sm.Decide(device, DefaultKeyInform(), Site, Now));
        string newKey = device.DesiredAuthKey!;
        string cfgVersion = adoptDecision.CfgVersion;

        // Step 5: the device re-informs with the new authkey.
        var reInform = new IncomingInform
        {
            UsedDefaultKey = false,
            AuthKeyUsed = newKey,
            ReportedCfgVersion = cfgVersion,
        };
        var decision = sm.Decide(device, reInform, Site, Now.AddSeconds(5));

        Assert.Equal(AdoptionState.Adopted, device.State);
        Assert.True(device.AdoptionCompleted);
        Assert.Equal(newKey, device.DeviceInformAuthKey);

        // cfgversion matches what was pushed: routine loop answers noop.
        var noop = Assert.IsType<InformDecision.Noop>(decision);
        Assert.Equal(10, noop.Interval);
        Assert.Equal(cfgVersion, device.KnownCfgVersion);
    }

    [Fact]
    public void ReInformWithWrongNewKey_DoesNotCompleteAdoption()
    {
        var sm = NewMachine();
        var device = new DeviceRecord("001122334455");
        sm.BeginAdopt(device, Now);
        sm.Decide(device, DefaultKeyInform(), Site, Now);

        var reInform = new IncomingInform
        {
            UsedDefaultKey = false,
            AuthKeyUsed = "00000000000000000000000000000000",
            ReportedCfgVersion = device.ExpectedCfgVersion,
        };
        sm.Decide(device, reInform, Site, Now.AddSeconds(5));

        Assert.Equal(AdoptionState.Adopting, device.State);
        Assert.False(device.AdoptionCompleted);
    }

    // --- routine inform loop (doc 06) ---

    private DeviceRecord AdoptedDevice(AdoptionStateMachine sm, out string cfgVersion)
    {
        var device = new DeviceRecord("001122334455");
        sm.BeginAdopt(device, Now);
        var adopt = Assert.IsType<InformDecision.SetParam>(
            sm.Decide(device, DefaultKeyInform(), Site, Now));
        cfgVersion = adopt.CfgVersion;
        sm.Decide(device, new IncomingInform
        {
            UsedDefaultKey = false,
            AuthKeyUsed = device.DesiredAuthKey!,
            ReportedCfgVersion = cfgVersion,
        }, Site, Now.AddSeconds(5));
        Assert.Equal(AdoptionState.Adopted, device.State);
        return device;
    }

    [Fact]
    public void AdoptedDevice_CfgVersionMismatch_FullConfigPush()
    {
        var sm = NewMachine();
        var device = AdoptedDevice(sm, out string oldCfgVersion);
        device.SystemCfgJson = """{"radio":{"channel":6}}""";
        string staleCfgVersion = "fedcba9876543210";

        var decision = sm.Decide(device, new IncomingInform
        {
            UsedDefaultKey = false,
            AuthKeyUsed = device.DesiredAuthKey!,
            ReportedCfgVersion = staleCfgVersion,
        }, Site, Now.AddSeconds(10));

        var setParam = Assert.IsType<InformDecision.SetParam>(decision);
        // system_cfg + mgmt_cfg + fresh cfgversion + 300 s test-and-commit window.
        Assert.Equal("""{"radio":{"channel":6}}""", setParam.SystemCfgJson);
        Assert.Equal(300, setParam.CfgTimeout);
        Assert.True(CfgVersion.IsValid(setParam.CfgVersion));
        Assert.NotEqual(oldCfgVersion, setParam.CfgVersion);
        Assert.Equal(setParam.CfgVersion, device.ExpectedCfgVersion);
        Assert.Equal(staleCfgVersion, device.KnownCfgVersion); // known = cur
        Assert.Contains($"cfgversion={setParam.CfgVersion}\n", setParam.MgmtCfg);
    }

    [Fact]
    public void AdoptedDevice_CfgVersionMismatch_WithoutSystemCfg_NoCfgTimeout()
    {
        var sm = NewMachine();
        var device = AdoptedDevice(sm, out _);

        var decision = sm.Decide(device, new IncomingInform
        {
            UsedDefaultKey = false,
            AuthKeyUsed = device.DesiredAuthKey!,
            ReportedCfgVersion = "fedcba9876543210",
        }, Site, Now.AddSeconds(10));

        var setParam = Assert.IsType<InformDecision.SetParam>(decision);
        Assert.Null(setParam.SystemCfgJson);
        Assert.Null(setParam.CfgTimeout);
    }

    [Fact]
    public void AdoptedDevice_CfgVersionMatch_NoopWithInterval()
    {
        var sm = NewMachine();
        var device = AdoptedDevice(sm, out string cfgVersion);

        var decision = sm.Decide(device, new IncomingInform
        {
            UsedDefaultKey = false,
            AuthKeyUsed = device.DesiredAuthKey!,
            ReportedCfgVersion = cfgVersion,
        }, Site, Now.AddSeconds(10));

        var noop = Assert.IsType<InformDecision.Noop>(decision);
        Assert.Equal(10, noop.Interval);
        Assert.Equal(cfgVersion, device.KnownCfgVersion); // resynced on match
    }

    [Fact]
    public void AdoptedDevice_InformWithOldKey_RotatesKeyViaSetParam()
    {
        // Doc 04: stored x_authkey differs from the key the device used ->
        // a setparam with a fresh mgmt_cfg carrying the desired authkey.
        var sm = NewMachine();
        var device = AdoptedDevice(sm, out string cfgVersion);
        string oldKey = "11111111111111111111111111111111";
        device.AuthKeys.Add(oldKey);

        var decision = sm.Decide(device, new IncomingInform
        {
            UsedDefaultKey = false,
            AuthKeyUsed = oldKey,
            ReportedCfgVersion = cfgVersion,
        }, Site, Now.AddSeconds(10));

        var setParam = Assert.IsType<InformDecision.SetParam>(decision);
        Assert.Contains($"authkey={device.DesiredAuthKey}\n", setParam.MgmtCfg);
        Assert.Null(setParam.SystemCfgJson); // key resync only, not a config push
    }
}
