using OpenInform.Core.Adoption;

namespace OpenInform.Core.Tests;

/// <summary>
/// mgmt_cfg is a "key=value\n" line string whose fields are emitted in the
/// generator's order (doc 05, section 4).
/// </summary>
public class MgmtCfgTests
{
    [Fact]
    public void Build_AllFieldsSet_DocumentedOrderAndExactFormat()
    {
        var mgmtCfg = new MgmtCfg
        {
            CfgVersion = "0123456789abcdef",
            SelfrunGuestMode = "oray",
            LedEnabled = true,
            StunUrl = "stun://controller.example:3478",
            MgmtUrl = "https://controller.example:8443",
            IsSetupCompleted = true,
            AuthKey = "ba86f2bbe107c7c57eb5f2690775c712",
            InformUrl = "http://controller.example:8080/inform",
        };

        Assert.Equal(
            "capability=notif,notif-assoc-stat\n" +
            "selfrun_guest_mode=oray\n" +
            "cfgversion=0123456789abcdef\n" +
            "led_enabled=true\n" +
            "stun_url=stun://controller.example:3478\n" +
            "mgmt_url=https://controller.example:8443\n" +
            "is_setup_completed=true\n" +
            "authkey=ba86f2bbe107c7c57eb5f2690775c712\n" +
            "inform_url=http://controller.example:8080/inform\n" +
            "use_aes_gcm=true\n" +
            "report_crash=true\n",
            mgmtCfg.Build());
    }

    [Fact]
    public void Build_MinimalFields_OmitsNulls_KeepsDefaults()
    {
        var mgmtCfg = new MgmtCfg { CfgVersion = "0123456789abcdef" };

        Assert.Equal(
            "capability=notif,notif-assoc-stat\n" +
            "cfgversion=0123456789abcdef\n" +
            "use_aes_gcm=true\n" +
            "report_crash=true\n",
            mgmtCfg.Build());
    }

    [Fact]
    public void Build_EveryLineEndsWithNewline()
    {
        var mgmtCfg = new MgmtCfg { CfgVersion = "0123456789abcdef", LedEnabled = false };

        string built = mgmtCfg.Build();
        Assert.EndsWith("\n", built);
        Assert.DoesNotContain("\n\n", built);
        Assert.Contains("led_enabled=false\n", built);
    }
}
