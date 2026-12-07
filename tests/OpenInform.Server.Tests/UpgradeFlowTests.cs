using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

/// <summary>Stages a throwaway firmware store (catalog + one image) next to the test database.</summary>
public class FirmwareServerFactory : OpenInformServerFactory
{
    public const string TargetVersion = "2.1.8.971";
    public const string ImageFileName = "test-firmware.bin";
    public static readonly byte[] ImageBytes = "fake-firmware-image"u8.ToArray();

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"openinform-firmware-tests-{Guid.NewGuid():N}");

    public FirmwareServerFactory()
    {
        Directory.CreateDirectory(Path.Combine(_root, "USWED36", TargetVersion));
        File.WriteAllBytes(Path.Combine(_root, "USWED36", TargetVersion, ImageFileName), ImageBytes);
        File.WriteAllText(Path.Combine(_root, "firmware-catalog.json"), $$"""
            {
              "platforms": [
                {
                  "rawModel": "USWED36",
                  "models": ["USM25G8", "USM25G8P"],
                  "versions": [
                    {
                      "version": "{{TargetVersion}}",
                      "fileName": "{{ImageFileName}}",
                      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                      "md5": "0123456789abcdef0123456789abcdef01"
                    }
                  ]
                }
              ]
            }
            """);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Firmware:Root"] = _root,
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Store still held; the OS temp cleaner will get it.
            }
        }
    }
}

/// <summary>
/// The firmware-upgrade cycle of docs/firmware-upgrades.md end to end:
/// request queues the trigger, the next inform carries the "upgrade"
/// response with a URL on the inform host, the device downloads from
/// /dl/firmware-cached, progress arrives as inform_as_notif payloads, and
/// the inform with the new version closes the run as Done. Distinct MACs per
/// test: the class shares one factory and database.
/// </summary>
public class UpgradeFlowTests(FirmwareServerFactory factory) : IClassFixture<FirmwareServerFactory>
{
    private const string HappyMac = "942a6f100001";
    private const string ErrorMac = "942a6f100002";
    private const string RailMac = "942a6f100003";
    private const string RailMac2 = "942a6f100004";
    private const string UrlMac = "942a6f100005";

    private const string ExpectedUrl =
        "http://controller.test:8080/dl/firmware-cached/USWED36/2.1.8.971/test-firmware.bin";

    private static string InformJson(string version, string cfgVersion) =>
        $$"""{"cfgversion":"{{cfgVersion}}","model":"USM25G8","model_display":"USW-Flex-2.5G-8","version":"{{version}}","ip":"198.51.100.32"}""";

    private static string NotifJson(string version, string cfgVersion, string payload) =>
        $$"""{"cfgversion":"{{cfgVersion}}","model":"USM25G8","model_display":"USW-Flex-2.5G-8","version":"{{version}}","inform_as_notif":true,"notif_reason":"event","notif_payload":{{payload}}}""";

    private static async Task<JsonDocument> PostInformAsync(HttpClient client, string macHex, string authKey, string json)
    {
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, json, authKey: authKey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await InformFixtures.DecryptResponseAsync(response, authKey);
    }

    /// <summary>Adopts the device and lands + acks the initial provision push, so upgrade pre-checks pass.</summary>
    private static async Task<(string AuthKey, string CfgVersion)> AdoptAndSyncAsync(
        HttpClient client, string macHex, string macColon)
    {
        var first = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson("2.1.5.958", "dddddddddddddddd"))));
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);

        var adopt = await client.PostAsync($"/api/devices/{macColon}/adopt", content: null);
        Assert.Equal(HttpStatusCode.Accepted, adopt.StatusCode);

        using var adoptResponse = await PostInformAsync(client, macHex, InformCrypto.DefaultAuthKey,
            InformJson("2.1.5.958", "dddddddddddddddd"));
        Assert.Equal("setparam", adoptResponse.RootElement.GetProperty("_type").GetString());
        var mgmtCfg = InformFixtures.ParseMgmtCfg(adoptResponse.RootElement.GetProperty("mgmt_cfg").GetString()!);
        var authKey = mgmtCfg["authkey"];

        // The same inform carries the initial provision push (queued by the
        // adopt click); report its cfgversion to close the drift.
        var pushCfgVersion = adoptResponse.RootElement.TryGetProperty("system_cfg", out _)
            ? adoptResponse.RootElement.GetProperty("cfgversion").GetString()!
            : null;
        if (pushCfgVersion is null)
        {
            using var push = await PostInformAsync(client, macHex, authKey, InformJson("2.1.5.958", mgmtCfg["cfgversion"]));
            Assert.Equal("setparam", push.RootElement.GetProperty("_type").GetString());
            pushCfgVersion = push.RootElement.GetProperty("cfgversion").GetString()!;
        }

        using var noop = await PostInformAsync(client, macHex, authKey, InformJson("2.1.5.958", pushCfgVersion));
        Assert.Equal("noop", noop.RootElement.GetProperty("_type").GetString());
        return (authKey, pushCfgVersion);
    }

    private static async Task<JsonDocument> UpgradeStatusAsync(HttpClient client, string macColon)
    {
        var response = await client.GetAsync($"/api/devices/{macColon}/upgrade");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }

    [Fact]
    public async Task FullCycle_TriggerDownloadProgressCompletion()
    {
        using var client = factory.CreateClient();
        var (authKey, cfgVersion) = await AdoptAndSyncAsync(client, HappyMac, "94:2a:6f:10:00:01");

        var request = await client.PostAsync("/api/devices/94:2a:6f:10:00:01/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        // The next inform carries the trigger; the URL must be on the inform
        // host (the only address an island device can reach).
        using var trigger = await PostInformAsync(client, HappyMac, authKey, InformJson("2.1.5.958", cfgVersion));
        Assert.Equal("upgrade", trigger.RootElement.GetProperty("_type").GetString());
        Assert.Equal(FirmwareServerFactory.TargetVersion, trigger.RootElement.GetProperty("version").GetString());
        Assert.Equal(ExpectedUrl, trigger.RootElement.GetProperty("url").GetString());
        Assert.True(trigger.RootElement.TryGetProperty("sha256sum", out _));
        Assert.True(trigger.RootElement.TryGetProperty("md5sum", out _));

        // The device downloads the image from this server.
        var download = await client.GetAsync("/dl/firmware-cached/USWED36/2.1.8.971/test-firmware.bin");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(FirmwareServerFactory.ImageBytes, await download.Content.ReadAsByteArrayAsync());

        using (var status = await UpgradeStatusAsync(client, "94:2a:6f:10:00:01"))
            Assert.Equal("Requested", status.RootElement.GetProperty("state").GetString());

        // Progress rides ordinary informs as inform_as_notif payloads.
        using (var downloading = await PostInformAsync(client, HappyMac, authKey,
                   NotifJson("2.1.5.958", cfgVersion, """{"up_type":"UpgradeReady","up_stage":"FWDownloading"}""")))
            Assert.Equal("noop", downloading.RootElement.GetProperty("_type").GetString());
        using (var status = await UpgradeStatusAsync(client, "94:2a:6f:10:00:01"))
            Assert.Equal("Downloading", status.RootElement.GetProperty("state").GetString());

        using (await PostInformAsync(client, HappyMac, authKey,
                   NotifJson("2.1.5.958", cfgVersion, """{"up_type":"UpgradeReady","up_stage":"FWCheckOK"}""")))
        { }
        using (var status = await UpgradeStatusAsync(client, "94:2a:6f:10:00:01"))
            Assert.Equal("Writing", status.RootElement.GetProperty("state").GetString());

        // The device flashes, reboots, and informs with the new version.
        using (await PostInformAsync(client, HappyMac, authKey, InformJson("2.1.8.971", cfgVersion)))
        { }
        using (var status = await UpgradeStatusAsync(client, "94:2a:6f:10:00:01"))
        {
            Assert.Equal("Done", status.RootElement.GetProperty("state").GetString());
            Assert.False(status.RootElement.GetProperty("completedAt").ValueKind is JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task SameVersionReflash_TriggerStillFires_CompletesAfterWriting()
    {
        using var client = factory.CreateClient();
        const string macHex = "942a6f100006";
        const string macColon = "94:2a:6f:10:00:06";
        var (authKey, cfgVersion) = await AdoptAndSyncAsync(client, macHex, macColon);

        // The device already runs the catalog target version (same-version reflash).
        using (await PostInformAsync(client, macHex, authKey,
                   InformJson(FirmwareServerFactory.TargetVersion, cfgVersion)))
        { }

        var request = await client.PostAsync($"/api/devices/{macColon}/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        // The inform right after the request reports the target version already;
        // the run must stay Requested and the trigger must still go out.
        using (var trigger = await PostInformAsync(client, macHex, authKey,
                   InformJson(FirmwareServerFactory.TargetVersion, cfgVersion)))
            Assert.Equal("upgrade", trigger.RootElement.GetProperty("_type").GetString());
        using (var status = await UpgradeStatusAsync(client, macColon))
            Assert.Equal("Requested", status.RootElement.GetProperty("state").GetString());

        // Write phase (FWCheckOK allows Requested -> Writing), then the
        // post-reboot inform at the same version closes the run.
        using (await PostInformAsync(client, macHex, authKey,
                   NotifJson(FirmwareServerFactory.TargetVersion, cfgVersion,
                       """{"up_type":"UpgradeReady","up_stage":"FWCheckOK"}""")))
        { }
        using (await PostInformAsync(client, macHex, authKey,
                   InformJson(FirmwareServerFactory.TargetVersion, cfgVersion)))
        { }
        using var done = await UpgradeStatusAsync(client, macColon);
        Assert.Equal("Done", done.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public async Task DownloadError_MarksRunFailedWithDeviceReason()
    {
        using var client = factory.CreateClient();
        var (authKey, cfgVersion) = await AdoptAndSyncAsync(client, ErrorMac, "94:2a:6f:10:00:02");

        var request = await client.PostAsync("/api/devices/94:2a:6f:10:00:02/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        using (var trigger = await PostInformAsync(client, ErrorMac, authKey, InformJson("2.1.5.958", cfgVersion)))
            Assert.Equal("upgrade", trigger.RootElement.GetProperty("_type").GetString());

        // The captured island failure: gateway-less device, unreachable URL.
        using (await PostInformAsync(client, ErrorMac, authKey,
                   NotifJson("2.1.5.958", cfgVersion,
                       """{"up_type":"UpgradeError","reason":"FirmwareDownloadFailed","curl_rc":28674,"http_rc":28674}""")))
        { }

        using var status = await UpgradeStatusAsync(client, "94:2a:6f:10:00:02");
        Assert.Equal("Failed", status.RootElement.GetProperty("state").GetString());
        Assert.Equal("FirmwareDownloadFailed (curl_rc=28674, http_rc=28674)",
            status.RootElement.GetProperty("failureReason").GetString());
    }

    [Fact]
    public async Task SafetyRails_SiteBusyAndUnacknowledgedPush()
    {
        using var client = factory.CreateClient();
        var (authKey, cfgVersion) = await AdoptAndSyncAsync(client, RailMac, "94:2a:6f:10:00:03");
        var (authKey2, _) = await AdoptAndSyncAsync(client, RailMac2, "94:2a:6f:10:00:04");

        // One active upgrade per site: the second request is refused.
        var first = await client.PostAsync("/api/devices/94:2a:6f:10:00:03/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var second = await client.PostAsync("/api/devices/94:2a:6f:10:00:04/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        // And a duplicate request for the same device is refused.
        var duplicate = await client.PostAsync("/api/devices/94:2a:6f:10:00:03/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // Fail the active upgrade so the rail under test below is the
        // pre-check alone, then raise the flag: an inform acknowledging the
        // synced cfgversion would clear it again, so no inform in between.
        using (var fail = await PostInformAsync(client, RailMac, authKey,
                   NotifJson("2.1.5.958", cfgVersion, """{"up_type":"UpgradeError","reason":"FWWriteFailed"}""")))
        { }

        // An unacknowledged config push blocks the trigger.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var device = await db.Devices.SingleAsync(d => d.MAC == RailMac);
            device.ProvisionAckPending = true;
            await db.SaveChangesAsync();
        }
        var blocked = await client.PostAsync("/api/devices/94:2a:6f:10:00:03/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
    }

    [Fact]
    public async Task Trigger_PrefersConnectionAuthority_OverConfiguredInformUrl()
    {
        using var client = factory.CreateClient();
        var (authKey, cfgVersion) = await AdoptAndSyncAsync(client, UrlMac, "94:2a:6f:10:00:05");

        var request = await client.PostAsync("/api/devices/94:2a:6f:10:00:05/upgrade", content: null);
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        using var scope = factory.Services.CreateScope();
        var upgrades = scope.ServiceProvider.GetRequiredService<FirmwareUpgradeService>();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var device = await db.Devices.SingleAsync(d => d.MAC == UrlMac);

        // Multi-homed box: the interface the device reached us on wins over
        // the configured inform URL.
        var decision = await upgrades.BuildUpgradeDecisionAsync(device, CancellationToken.None, "198.51.100.47:8081");
        Assert.NotNull(decision);
        Assert.Equal("http://198.51.100.47:8081/dl/firmware-cached/USWED36/2.1.8.971/test-firmware.bin",
            decision!.Url);

        // Without a connection authority the configured inform URL applies.
        var fallback = await upgrades.BuildUpgradeDecisionAsync(device, CancellationToken.None);
        Assert.NotNull(fallback);
        Assert.Equal(ExpectedUrl, fallback!.Url);

        // Close the run: the class shares one site, and an open upgrade
        // would block every later request (one active upgrade per site).
        using (await PostInformAsync(client, UrlMac, authKey,
                   NotifJson("2.1.5.958", cfgVersion, """{"up_type":"UpgradeError","reason":"FWWriteFailed"}""")))
        { }
    }

    [Fact]
    public async Task DownloadEndpoint_UnknownImage_Returns404()
    {
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/dl/firmware-cached/USWED36/9.9.9/nope.bin")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/dl/firmware-cached/../../etc/passwd")).StatusCode);
    }

    [Fact]
    public async Task ImagesEndpoint_ListsStagedCatalog()
    {
        using var client = factory.CreateClient();
        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/firmware/images"));
        var platform = doc.RootElement.EnumerateArray().Single();
        Assert.Equal("USWED36", platform.GetProperty("rawModel").GetString());
        var version = platform.GetProperty("versions").EnumerateArray().Single();
        Assert.Equal(FirmwareServerFactory.TargetVersion, version.GetProperty("version").GetString());
        Assert.True(version.GetProperty("filePresent").GetBoolean());
    }

    [Fact]
    public async Task Gui_IndexServedAtRoot()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/html", response.Content.Headers.ContentType?.ToString());
        Assert.Contains("OpenInform Controller", await response.Content.ReadAsStringAsync());
    }
}
