using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Server.Security;
using OpenInform.Unifi;

namespace OpenInform.Server.Tests;

/// <summary>
/// The UniFi-neighbor feature (docs/neighbor-migration.md): read-only
/// device shadow (no authkey may leak), move-in (key-import seed + automatic
/// adoption on arrival), and move-out (release carrying the UniFi inform
/// URL). The Mongo store is faked; the Mongo wire client itself is covered
/// by OpenInform.Unifi.Tests.
/// </summary>
public class UnifiNeighborFlowTests(UnifiNeighborServerFactory factory) : IClassFixture<UnifiNeighborServerFactory>
{
    private const string MoveInMacColon = "1c:6a:1b:10:00:36";
    private const string MoveInMacHex = "1c6a1b100036";
    private const string MoveInAuthkey = "00112233445566778899aabbccddeeff";

    private static string InformJson(string cfgVersion) =>
        $$"""{"cfgversion":"{{cfgVersion}}","model":"USM25G8","model_display":"USW-Flex-2.5G-8","version":"2.1.8.971","ip":"198.51.100.32"}""";

    private static UnifiNeighborDevice AdoptedNeighbor(string mac = MoveInMacColon, string? authkey = MoveInAuthkey) =>
        new(mac, "switch-11", "USM25G8", "USW-Flex-2.5G-8", "198.51.100.33", "2.1.8.971",
            Adopted: true, LastSeen: DateTime.UtcNow, InformUrl: "http://198.51.100.31:8080/inform",
            CfgVersion: "aaaaaaaabbbbbbbb", AuthkeyHex: authkey, InformIp: "198.51.100.31");

    [Fact]
    public async Task List_Enabled_ReturnsDevices_WithoutAuthkey()
    {
        using var client = factory.CreateClient();
        factory.Neighbor.Devices.Add(AdoptedNeighbor("9c:05:d6:10:01:09"));

        var response = await client.GetAsync("/api/unifi-neighbor/devices");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("9c:05:d6:10:01:09", body);
        Assert.Contains("switch-11", body);
        Assert.DoesNotContain(MoveInAuthkey, body);
        Assert.DoesNotContain("authkey", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Import_SeedsPreservedKey_ArrivalCompletesAdoption()
    {
        using var client = factory.CreateClient();
        const string macHex = "1c6a1b100040";
        const string macColon = "1c:6a:1b:10:00:40";
        const string authkey = "00112233445566778899aabbccddee01";

        var import = await client.PostAsJsonAsync($"/api/unifi-neighbor/devices/{macColon}/import", new
        {
            authkeyHex = authkey,
            cfgVersion = "aaaaaaaabbbbbbbb",
            name = "canary",
            model = "USM25G8",
            modelDisplay = "USW-Flex-2.5G-8",
            ip = "198.51.100.33",
            firmwareVersion = "2.1.8.971",
        });
        Assert.Equal(HttpStatusCode.Accepted, import.StatusCode);

        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson("aaaaaaaabbbbbbbb"), authKey: authkey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var push = await InformFixtures.DecryptResponseAsync(response, authkey);
        Assert.Equal("setparam", push.RootElement.GetProperty("_type").GetString());
        var pushCfg = push.RootElement.GetProperty("cfgversion").GetString()!;

        var ack = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson(pushCfg), authKey: authkey)));
        Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
        var device = await client.GetFromJsonAsync<JsonElement>($"/api/devices/{macColon}");
        Assert.Equal("Adopted", device.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Import_U7Pro_EncryptsProfileAndProvisionsCapturedIntent()
    {
        using var client = factory.CreateClient();
        const string macHex = "245a4c100090";
        const string macColon = "24:5a:4c:10:00:90";
        const string authkey = "00112233445566778899aabbccddee90";
        const string passphrase = "ap-passphrase-not-for-api";
        var profile = new
        {
            schemaVersion = 1,
            model = "U7PRO",
            settings = new[]
            {
                new { key = "unifi.key", value = "captured-key-to-replace" },
                new { key = "radio.1.phyname", value = "wifi0" },
                new { key = "aaa.1.id", value = "captured-site" },
                new { key = "aaa.1.wpa.psk", value = passphrase },
                new { key = "mesh.psk", value = "mesh-passphrase-not-for-api" },
            },
        };

        var import = await client.PostAsJsonAsync($"/api/unifi-neighbor/devices/{macColon}/import", new
        {
            authkeyHex = authkey,
            cfgVersion = "aaaaaaaabbbbbbbb",
            name = "u7-pro",
            model = "U7PRO",
            modelDisplay = "U7-Pro",
            ip = "198.51.100.90",
            firmwareVersion = "1.0.20.14330",
            apMigrationProfile = profile,
        });
        Assert.Equal(HttpStatusCode.Accepted, import.StatusCode);
        Assert.DoesNotContain(passphrase, await import.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var stored = (await db.Devices.SingleAsync(d => d.MAC == macHex)).ProtectedApMigrationProfile;
            Assert.NotNull(stored);
            Assert.DoesNotContain(passphrase, stored);
            var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
            Assert.Contains(passphrase, protector.Unprotect(stored));
        }

        var informJson = """{"cfgversion":"aaaaaaaabbbbbbbb","model":"U7PRO","model_display":"U7-Pro","version":"1.0.20.14330","ip":"198.51.100.90"}""";
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, informJson, authKey: authkey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var push = await InformFixtures.DecryptResponseAsync(response, authkey);
        var systemCfg = push.RootElement.GetProperty("system_cfg").GetString()!;
        Assert.Contains($"aaa.1.wpa.psk={passphrase}", systemCfg);
        Assert.Contains("mesh.psk=mesh-passphrase-not-for-api", systemCfg);
        Assert.Contains($"unifi.key={authkey}", systemCfg);

        var devices = await client.GetAsync("/api/devices");
        Assert.DoesNotContain(passphrase, await devices.Content.ReadAsStringAsync());
        var device = await client.GetAsync($"/api/devices/{macColon}");
        Assert.DoesNotContain(passphrase, await device.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Import_U7Pro_RequiresProfileAndValidKey()
    {
        using var client = factory.CreateClient();
        var missingProfile = await client.PostAsJsonAsync(
            "/api/unifi-neighbor/devices/24:5a:4c:10:00:91/import", new
            {
                authkeyHex = MoveInAuthkey,
                model = "U7PRO",
                modelDisplay = "U7-Pro",
            });
        Assert.Equal(HttpStatusCode.BadRequest, missingProfile.StatusCode);

        var missingKey = await client.PostAsJsonAsync(
            "/api/unifi-neighbor/devices/24:5a:4c:10:00:92/import", new
            {
                model = "USM25G8",
                modelDisplay = "USW-Flex-2.5G-8",
            });
        Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
    }

    [Fact]
    public async Task Move_SeedsKeyImport_AutoRepoints_ArrivalCompletesAdoption()
    {
        using var client = factory.CreateClient();
        factory.Neighbor.Devices.Add(AdoptedNeighbor());

        var move = await client.PostAsync($"/api/unifi-neighbor/devices/{MoveInMacColon}/move", content: null);
        Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
        var moveBody = await move.Content.ReadAsStringAsync();
        Assert.Contains("will arrive", moveBody);
        Assert.DoesNotContain("Override Inform Host", moveBody);

        // The repoint went to the UniFi side as devmgr "migrate", targeting
        // the inform_ip the device already reaches this box on, with our port.
        var call = Assert.Single(factory.ControllerApi.Calls, c => c.Mac == MoveInMacColon);
        Assert.Equal("default", call.Site);
        Assert.Equal(MoveInMacColon, call.Mac);
        Assert.Equal("http://198.51.100.31:8080/inform", call.InformUrl);

        // The seeded row: pending, carrying the UniFi authkey and current
        // cfgversion (key-import; the key is NOT rotated on move-in).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var device = await db.Devices.SingleAsync(d => d.MAC == MoveInMacHex);
            Assert.Equal(MoveInAuthkey, device.AuthkeyHex);
            Assert.Equal("aaaaaaaabbbbbbbb", device.CfgVersion);
            Assert.Equal("switch-11", device.Name);
            Assert.Null(device.AdoptedAt);
        }

        // The repointed device's first inform completes the adoption by key
        // match and already carries the queued initial provision push (full
        // system_cfg, no authkey rotation).
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(MoveInMacHex, InformJson("aaaaaaaabbbbbbbb"), authKey: MoveInAuthkey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var push = await InformFixtures.DecryptResponseAsync(response, MoveInAuthkey);
        Assert.Equal("setparam", push.RootElement.GetProperty("_type").GetString());
        Assert.True(push.RootElement.TryGetProperty("system_cfg", out _));
        var pushCfg = push.RootElement.GetProperty("cfgversion").GetString()!;

        // Ack the push -> noop, device adopted and in sync with its UniFi key.
        var ack = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(MoveInMacHex, InformJson(pushCfg), authKey: MoveInAuthkey)));
        Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
        using var acked = await InformFixtures.DecryptResponseAsync(ack, MoveInAuthkey);
        Assert.Equal("noop", acked.RootElement.GetProperty("_type").GetString());

        var device2 = await client.GetFromJsonAsync<JsonElement>($"/api/devices/{MoveInMacColon}");
        Assert.Equal("Adopted", device2.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Move_ExplicitInformUrl_OverridesNeighborInformIp()
    {
        using var client = factory.CreateClient();
        const string mac = "1c:6a:1b:10:02:36";
        const string targetUrl = "http://198.51.100.61:8081/inform";
        factory.Neighbor.Devices.Add(AdoptedNeighbor(mac) with { InformIp = "2001:db8::61" });

        var move = await client.PostAsJsonAsync($"/api/unifi-neighbor/devices/{mac}/move", new { informUrl = targetUrl });

        Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
        var call = Assert.Single(factory.ControllerApi.Calls, c => c.Mac == mac);
        Assert.Equal(targetUrl, call.InformUrl);
    }

    [Fact]
    public async Task Move_AutomaticIpv6InformIp_BuildsBracketedUrl()
    {
        using var client = factory.CreateClient();
        const string mac = "1c:6a:1b:10:02:37";
        factory.Neighbor.Devices.Add(AdoptedNeighbor(mac) with { InformIp = "2001:db8::61" });

        var move = await client.PostAsync($"/api/unifi-neighbor/devices/{mac}/move", content: null);

        Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
        var call = Assert.Single(factory.ControllerApi.Calls, c => c.Mac == mac);
        Assert.Equal("http://[2001:db8::61]:8080/inform", call.InformUrl);
    }

    [Fact]
    public async Task Move_RepointFailure_StillSeeds_AndFallsBackToManualInstructions()
    {
        using var client = factory.CreateClient();
        factory.Neighbor.Devices.Add(AdoptedNeighbor("1c:6a:1b:10:01:19", authkey: "ff112233445566778899aabbccddee00"));
        factory.ControllerApi.ThrowOnCall = new HttpRequestException("connection refused");
        try
        {
            var move = await client.PostAsync("/api/unifi-neighbor/devices/1c:6a:1b:10:01:19/move", content: null);
            Assert.Equal(HttpStatusCode.Accepted, move.StatusCode);
            var body = await move.Content.ReadFromJsonAsync<JsonElement>();
            var repoint = body.GetProperty("repoint");
            Assert.True(repoint.GetProperty("attempted").GetBoolean());
            Assert.False(repoint.GetProperty("succeeded").GetBoolean());
            Assert.Contains("connection refused", repoint.GetProperty("error").GetString());
            Assert.Contains("Override Inform Host", body.GetProperty("instructions").GetString());

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            Assert.True(await db.Devices.AnyAsync(d => d.MAC == "1c6a1b100119"));
        }
        finally
        {
            factory.ControllerApi.ThrowOnCall = null;
        }
    }

    [Fact]
    public async Task Move_RejectsNonAdopted_AndUnknown()
    {
        using var client = factory.CreateClient();
        factory.Neighbor.Devices.Add(AdoptedNeighbor("24:5a:4c:10:01:22") with { Adopted = false, AuthkeyHex = null });

        var notAdopted = await client.PostAsync("/api/unifi-neighbor/devices/24:5a:4c:10:01:22/move", content: null);
        Assert.Equal(HttpStatusCode.Conflict, notAdopted.StatusCode);

        var unknown = await client.PostAsync("/api/unifi-neighbor/devices/aa:bb:cc:10:00:2f/move", content: null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task MoveToUnifi_ReleaseCarriesTargetUrl()
    {
        using var client = factory.CreateClient();
        const string macHex = "245a4c100121";
        const string macColon = "24:5a:4c:10:01:21";
        const string targetUrl = "http://198.51.100.31:8080/inform";

        // Adopt + sync via the standard flow.
        var first = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson("dddddddddddddddd"))));
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted,
            (await client.PostAsync($"/api/devices/{macColon}/adopt", content: null)).StatusCode);
        string authKey;
        string syncedCfg;
        {
            var response = await client.PostAsync("/inform",
                InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson("dddddddddddddddd"))));
            using var adoptResponse = await InformFixtures.DecryptResponseAsync(response, InformCrypto.DefaultAuthKey);
            var mgmtCfg = InformFixtures.ParseMgmtCfg(adoptResponse.RootElement.GetProperty("mgmt_cfg").GetString()!);
            authKey = mgmtCfg["authkey"];
            var push = await client.PostAsync("/inform",
                InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson(mgmtCfg["cfgversion"]), authKey: authKey)));
            using var pushResponse = await InformFixtures.DecryptResponseAsync(push, authKey);
            syncedCfg = pushResponse.RootElement.GetProperty("cfgversion").GetString()!;
            var noop = await client.PostAsync("/inform",
                InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson(syncedCfg), authKey: authKey)));
            Assert.Equal(HttpStatusCode.OK, noop.StatusCode);
        }

        // Move to UniFi: release with the neighbor's inform URL as target.
        var release = await client.PostAsJsonAsync($"/api/devices/{macColon}/release", new { informUrl = targetUrl });
        Assert.Equal(HttpStatusCode.Accepted, release.StatusCode);

        var setparamResponse = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson(syncedCfg), authKey: authKey)));
        using var setparam = await InformFixtures.DecryptResponseAsync(setparamResponse, authKey);
        Assert.Equal("setparam", setparam.RootElement.GetProperty("_type").GetString());
        var releaseMgmtCfg = InformFixtures.ParseMgmtCfg(setparam.RootElement.GetProperty("mgmt_cfg").GetString()!);
        Assert.Equal(InformCrypto.DefaultAuthKey, releaseMgmtCfg["authkey"]);
        Assert.Equal(targetUrl, releaseMgmtCfg["inform_url"]);

        var gone = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson("ffffffffffffffff"))));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/devices/{macColon}")).StatusCode);
    }

    [Fact]
    public async Task Status_Enabled_DerivesNeighborInformUrl()
    {
        using var client = factory.CreateClient();
        var status = await client.GetFromJsonAsync<JsonElement>("/api/unifi-neighbor/status");
        Assert.True(status.GetProperty("enabled").GetBoolean());
        // Derived from the test InformUrl with the port swapped to 8080 (already 8080 here).
        Assert.Equal("http://controller.test:8080/inform", status.GetProperty("informUrl").GetString());
    }
}

/// <summary>With the integration disabled (the default), the endpoints refuse cleanly.</summary>
public class UnifiNeighborDisabledTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Fact]
    public async Task List_Disabled_503()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/unifi-neighbor/devices");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Status_Disabled_ReportsOff()
    {
        using var client = factory.CreateClient();
        var status = await client.GetFromJsonAsync<JsonElement>("/api/unifi-neighbor/status");
        Assert.False(status.GetProperty("enabled").GetBoolean());
    }
}
