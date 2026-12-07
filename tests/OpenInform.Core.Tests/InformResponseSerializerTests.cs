using System.Text;
using System.Text.Json;
using OpenInform.Core.Adoption;

namespace OpenInform.Core.Tests;

/// <summary>
/// The response JSON shapes of docs/protocol/06-config-push.md
/// ({"_type":...} serialized as the controller's OBJECT_MAPPER would).
/// </summary>
public class InformResponseSerializerTests
{
    private static string SerializeToString(InformDecision decision) =>
        Encoding.UTF8.GetString(InformResponseSerializer.Serialize(decision));

    [Fact]
    public void Noop_SerializesTypeAndInterval()
    {
        Assert.Equal(
            """{"_type":"noop","interval":10}""",
            SerializeToString(new InformDecision.Noop(10)));
    }

    [Fact]
    public void SetParam_AdoptionShape_CfgVersionAndMgmtCfgOnly()
    {
        string json = SerializeToString(
            new InformDecision.SetParam("0123456789abcdef", "cfgversion=0123456789abcdef\n"));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("setparam", root.GetProperty("_type").GetString());
        Assert.Equal("0123456789abcdef", root.GetProperty("cfgversion").GetString());
        Assert.Equal("cfgversion=0123456789abcdef\n", root.GetProperty("mgmt_cfg").GetString());
        Assert.False(root.TryGetProperty("system_cfg", out _));
        Assert.False(root.TryGetProperty("cfgtimeout", out _));
    }

    [Fact]
    public void SetParam_FullPush_IncludesSystemCfgAndCfgTimeout()
    {
        string json = SerializeToString(new InformDecision.SetParam(
            "0123456789abcdef",
            "cfgversion=0123456789abcdef\n",
            SystemCfgJson: """{"radio":{"channel":6}}""",
            CfgTimeout: 300));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("setparam", root.GetProperty("_type").GetString());
        Assert.Equal(300, root.GetProperty("cfgtimeout").GetInt32());
        Assert.Equal(6, root.GetProperty("system_cfg").GetProperty("radio").GetProperty("channel").GetInt32());
        Assert.Equal("cfgversion=0123456789abcdef\n", root.GetProperty("mgmt_cfg").GetString());
    }

    [Fact]
    public void SetDefault_SerializesTypeOnly()
    {
        Assert.Equal("""{"_type":"setdefault"}""", SerializeToString(new InformDecision.SetDefault()));
    }

    [Fact]
    public void Upgrade_SerializesVersionUrlAndSums()
    {
        // The captured live response (2026-09-21) plus the md5sum/sha256sum
        // fields the real controller merges in when it has them.
        Assert.Equal(
            """{"_type":"upgrade","version":"2.1.8.971","url":"http://198.51.100.31:8080/dl/firmware-cached/USWED36/2.1.8.971/fw.bin"}""",
            SerializeToString(new InformDecision.Upgrade(
                "2.1.8.971", "http://198.51.100.31:8080/dl/firmware-cached/USWED36/2.1.8.971/fw.bin")));

        Assert.Equal(
            """{"_type":"upgrade","version":"2.1.8.971","url":"http://x/fw.bin","md5sum":"aa","sha256sum":"bb"}""",
            SerializeToString(new InformDecision.Upgrade("2.1.8.971", "http://x/fw.bin", Md5Sum: "aa", Sha256Sum: "bb")));
    }

    [Fact]
    public void Reject_HasNoBody_SerializeThrows()
    {
        // A reject is answered with a bare HTTP status (doc 03 status table).
        Assert.Throws<ArgumentException>(
            () => InformResponseSerializer.Serialize(new InformDecision.Reject(404, "not adoptable")));
    }
}
