using OpenInform.Core.Config;
using OpenInform.Data.Entities;

namespace OpenInform.Core.Tests;

public class ApMigrationProfileTests
{
    private static readonly HashSet<string> DynamicKeys = new()
    {
        "system.anonymousid", "system.device_id", "system.cfgversion", "system.crc32",
    };

    [Fact]
    public void U7Pro_CapturedBaseline_PreservesManagedSettingsAndOrder()
    {
        var captured = GoldenFixture.LoadSystemCfg("setparam-u7-pro-baseline");
        var profile = ApMigrationProfile.FromCapturedSystemCfg("U7PRO", captured);
        var context = new ProvisionContext
        {
            ControllerVersion = "10.6.106",
            AnonymousControllerId = "11111111-1111-1111-1111-111111111111",
            AnonymousSiteId = "22222222-2222-2222-2222-222222222222",
            ReporterId = "33333333-3333-3333-3333-333333333333",
            SiteIdHex = "0123456789abcdef01234567",
            DeviceAuthKey = "00112233445566778899aabbccddeeff",
            Timezone = "UTC",
        };
        var device = new Device { Model = "U7PRO", ModelDisplay = "U7-Pro" };

        var result = SystemCfgBuilder.Build(device, context with { ApMigrationProfile = profile });

        Assert.NotNull(result);
        Assert.Null(result.SwitchportCfg);
        var expected = captured.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith('#'))
            .Where(line => !DynamicKeys.Contains(line.Split('=', 2)[0]))
            .Where(line => !line.StartsWith("unifi."))
            .ToArray();
        var actual = result.SystemCfg.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, actual.Where(line => !line.StartsWith("unifi.")).ToArray());
        Assert.Contains("aaa.1.wpa3.transition=enabled", actual);
        Assert.Contains("aaa.6.sae.psk.1.psk=<scrubbed-secret>", actual);
        Assert.Contains("mesh.psk=<scrubbed-secret>", actual);
        Assert.DoesNotContain("unifi.key=<scrubbed:device-key-32-hex>", actual);
        Assert.Contains("unifi.key=00112233445566778899aabbccddeeff", actual);
        Assert.DoesNotContain(actual, line => DynamicKeys.Contains(line.Split('=', 2)[0]));
    }

    [Fact]
    public void Parser_PreservesRepeatedKeysAndRejectsWrongModel()
    {
        var profile = ApMigrationProfile.FromCapturedSystemCfg(
            "U7PRO", "radio.1.phyname=wifi0\naaa.1.id=ssid\naaa.1.wpa.psk=first\naaa.1.wpa.psk=second\n");
        Assert.Equal(
            ["first", "second"],
            profile.Settings.Where(setting => setting.Key == "aaa.1.wpa.psk")
                .Select(setting => setting.Value).ToArray());
        Assert.Throws<ArgumentException>(() => ApMigrationProfile.FromCapturedSystemCfg(
            "USPM16", "radio.1.phyname=wifi0\naaa.1.id=ssid\n"));
    }

    [Fact]
    public void Builder_RejectsProfileForDifferentModel()
    {
        var profile = ApMigrationProfile.FromCapturedSystemCfg(
            "U7-Pro", GoldenFixture.LoadSystemCfg("setparam-u7-pro-baseline"));
        var context = new ProvisionContext
        {
            ControllerVersion = "10.6.106",
            AnonymousControllerId = "id",
            AnonymousSiteId = "id",
            ReporterId = "id",
            SiteIdHex = "0123456789abcdef01234567",
            DeviceAuthKey = "key",
            Timezone = "UTC",
            ApMigrationProfile = profile,
        };

        Assert.Throws<ArgumentException>(() => SystemCfgBuilder.Build(
            new Device { Model = "U7-Pro-XG" }, context));
    }
}
