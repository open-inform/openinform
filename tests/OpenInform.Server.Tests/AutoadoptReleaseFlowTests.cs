using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Inform;
using OpenInform.Data;

namespace OpenInform.Server.Tests;

/// <summary>
/// The auto-adopt toggle (global, default off: factory-key informs open the
/// ADOPTING window without an Adopt click) and the release/remove pair of
/// docs/protocol/05-adoption.md: release restores the factory authkey
/// and default inform URL and deletes the record on the factory re-inform;
/// remove deletes the record outright for offline devices. Distinct MACs per
/// test: the class shares one factory and database.
/// </summary>
public class AutoadoptReleaseFlowTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    private static string InformJson(string cfgVersion) =>
        $$"""{"cfgversion":"{{cfgVersion}}","model":"USM25G8","model_display":"USW-Flex-2.5G-8","version":"2.1.8.971","ip":"198.51.100.32"}""";

    private static async Task<JsonDocument> PostInformAsync(HttpClient client, string macHex, string authKey, string json)
    {
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, json, authKey: authKey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await InformFixtures.DecryptResponseAsync(response, authKey);
    }

    /// <summary>Adopts the device and acks the initial provision push, leaving it in sync.</summary>
    private static async Task<string> AdoptAndSyncAsync(HttpClient client, string macHex, string macColon)
    {
        var first = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformJson("dddddddddddddddd"))));
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);

        var adopt = await client.PostAsync($"/api/devices/{macColon}/adopt", content: null);
        Assert.Equal(HttpStatusCode.Accepted, adopt.StatusCode);

        using var adoptResponse = await PostInformAsync(client, macHex, InformCrypto.DefaultAuthKey,
            InformJson("dddddddddddddddd"));
        Assert.Equal("setparam", adoptResponse.RootElement.GetProperty("_type").GetString());
        var mgmtCfg = InformFixtures.ParseMgmtCfg(adoptResponse.RootElement.GetProperty("mgmt_cfg").GetString()!);
        var authKey = mgmtCfg["authkey"];

        using var push = await PostInformAsync(client, macHex, authKey, InformJson(mgmtCfg["cfgversion"]));
        Assert.Equal("setparam", push.RootElement.GetProperty("_type").GetString());
        var pushCfgVersion = push.RootElement.GetProperty("cfgversion").GetString()!;

        using var noop = await PostInformAsync(client, macHex, authKey, InformJson(pushCfgVersion));
        Assert.Equal("noop", noop.RootElement.GetProperty("_type").GetString());
        return authKey;
    }

    private async Task SetLastInformAtAsync(string macHex, DateTime value)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var device = await db.Devices.SingleAsync(d => d.MAC == macHex);
        device.LastInformAt = value;
        await db.SaveChangesAsync();
    }

    private async Task<bool> DeviceExistsAsync(string macHex)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        return await db.Devices.AnyAsync(d => d.MAC == macHex);
    }

    [Fact]
    public async Task Autoadopt_DisabledByDefault_FactoryInformGets404()
    {
        using var client = factory.CreateClient();
        var setting = await client.GetFromJsonAsync<JsonElement>("/api/settings/autoadopt");
        Assert.False(setting.GetProperty("enabled").GetBoolean());

        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform("245a4c100081", InformJson("dddddddddddddddd"))));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Autoadopt_Enabled_AdoptsWithoutClick()
    {
        using var client = factory.CreateClient();
        try
        {
            var enable = await client.PutAsJsonAsync("/api/settings/autoadopt", new { enabled = true });
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);

            // The very first factory inform already carries the adoption
            // setparam - no Adopt click, no 404 pacing.
            using var adoptResponse = await PostInformAsync(client, "245a4c100082",
                InformCrypto.DefaultAuthKey, InformJson("dddddddddddddddd"));
            Assert.Equal("setparam", adoptResponse.RootElement.GetProperty("_type").GetString());
            var mgmtCfg = InformFixtures.ParseMgmtCfg(adoptResponse.RootElement.GetProperty("mgmt_cfg").GetString()!);
            var authKey = mgmtCfg["authkey"];
            Assert.NotEqual(InformCrypto.DefaultAuthKey, authKey);

            using (await PostInformAsync(client, "245a4c100082", authKey, InformJson(mgmtCfg["cfgversion"]))) { }

            var device = await client.GetFromJsonAsync<JsonElement>("/api/devices/24:5a:4c:10:00:82");
            Assert.Equal("Adopted", device.GetProperty("state").GetString());
        }
        finally
        {
            await client.PutAsJsonAsync("/api/settings/autoadopt", new { enabled = false });
        }
    }

    [Fact]
    public async Task Release_OnlineDevice_FactoryReinformDeletes()
    {
        using var client = factory.CreateClient();
        var authKey = await AdoptAndSyncAsync(client, "245a4c100083", "24:5a:4c:10:00:83");

        var release = await client.PostAsync("/api/devices/24:5a:4c:10:00:83/release", content: null);
        Assert.Equal(HttpStatusCode.Accepted, release.StatusCode);

        // The next inform (still the rotated key) gets the release setparam:
        // factory authkey + factory inform URL.
        using var setparam = await PostInformAsync(client, "245a4c100083", authKey, InformJson("eeeeeeeeeeeeeeee"));
        Assert.Equal("setparam", setparam.RootElement.GetProperty("_type").GetString());
        var mgmtCfg = InformFixtures.ParseMgmtCfg(setparam.RootElement.GetProperty("mgmt_cfg").GetString()!);
        Assert.Equal(InformCrypto.DefaultAuthKey, mgmtCfg["authkey"]);
        Assert.Equal("http://unifi:8080/inform", mgmtCfg["inform_url"]);

        // The device confirms by re-informing with the factory key: 404 and
        // the record is gone.
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform("245a4c100083", InformJson("ffffffffffffffff"))));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(await DeviceExistsAsync("245a4c100083"));
    }

    [Fact]
    public async Task Migrate_OnlineDevice_PreservesAuthkeyAndSetsTarget()
    {
        using var client = factory.CreateClient();
        var authKey = await AdoptAndSyncAsync(client, "245a4c100086", "24:5a:4c:10:00:86");
        const string target = "http://127.0.0.1:8080/inform";

        var migrate = await client.PostAsJsonAsync("/api/devices/24:5a:4c:10:00:86/migrate", new { informUrl = target });
        Assert.Equal(HttpStatusCode.Accepted, migrate.StatusCode);

        using var setparam = await PostInformAsync(client, "245a4c100086", authKey, InformJson("eeeeeeeeeeeeeeee"));
        Assert.Equal("setparam", setparam.RootElement.GetProperty("_type").GetString());
        var mgmtCfg = InformFixtures.ParseMgmtCfg(setparam.RootElement.GetProperty("mgmt_cfg").GetString()!);
        Assert.Equal(target, mgmtCfg["inform_url"]);
        Assert.False(mgmtCfg.ContainsKey("authkey"));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var device = await db.Devices.SingleAsync(d => d.MAC == "245a4c100086");
        Assert.Equal(authKey, device.AuthkeyHex);
        Assert.True(device.ReleasePreserveAuthkey);
        Assert.Equal(target, device.ReleaseInformUrl);
    }

    [Fact]
    public async Task Migrate_RequiresAbsoluteHttpTarget()
    {
        using var client = factory.CreateClient();
        await AdoptAndSyncAsync(client, "245a4c100087", "24:5a:4c:10:00:87");

        var missing = await client.PostAsJsonAsync("/api/devices/24:5a:4c:10:00:87/migrate", new { });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var https = await client.PostAsJsonAsync("/api/devices/24:5a:4c:10:00:87/migrate", new { informUrl = "https://example.invalid/inform" });
        Assert.Equal(HttpStatusCode.BadRequest, https.StatusCode);
    }

    [Fact]
    public async Task Release_OfflineDevice_Conflict()
    {
        using var client = factory.CreateClient();
        await AdoptAndSyncAsync(client, "245a4c100084", "24:5a:4c:10:00:84");
        await SetLastInformAtAsync("245a4c100084", DateTime.UtcNow - TimeSpan.FromMinutes(10));

        var release = await client.PostAsync("/api/devices/24:5a:4c:10:00:84/release", content: null);
        Assert.Equal(HttpStatusCode.Conflict, release.StatusCode);
    }

    [Fact]
    public async Task Remove_OfflineDevice_Deletes_OnlineConflicts()
    {
        using var client = factory.CreateClient();
        await AdoptAndSyncAsync(client, "245a4c100085", "24:5a:4c:10:00:85");

        // Fresh from the sync informs: online, so plain removal is refused.
        var online = await client.DeleteAsync("/api/devices/24:5a:4c:10:00:85");
        Assert.Equal(HttpStatusCode.Conflict, online.StatusCode);

        await SetLastInformAtAsync("245a4c100085", DateTime.UtcNow - TimeSpan.FromMinutes(10));
        var offline = await client.DeleteAsync("/api/devices/24:5a:4c:10:00:85");
        Assert.Equal(HttpStatusCode.NoContent, offline.StatusCode);
        Assert.False(await DeviceExistsAsync("245a4c100085"));
    }
}
