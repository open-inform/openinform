using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Tests;

/// <summary>
/// The config viewer and its one-shot push: GET renders the intended config
/// fresh from site intent (nothing stored), POST queues operator-edited text
/// verbatim for the next inform (the next re-provision regenerates). Also
/// the supported-models catalog behind the GUI help popup.
/// </summary>
public class ConfigViewerTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    private const string ViewMac = "245a4c100091";
    private const string UnknownMac = "245a4c100092";
    private const string PushMac = "245a4c100093";
    private const string PendingMac = "245a4c100094";
    private const string MalformedMac = "245a4c100095";
    private const string OwnAuthKey = "0123456789abcdef0123456789abcdef";
    private const string SyncedCfg = "cccccccccccccccc";

    private async Task SeedDeviceAsync(string mac, string model, DeviceState state, bool adopted)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        db.Devices.Add(new Device
        {
            MAC = mac,
            Model = model,
            ModelDisplay = model,
            State = state,
            AdoptedAt = adopted ? DateTime.UtcNow : null,
            AuthkeyHex = adopted ? OwnAuthKey : null,
            CfgVersion = adopted ? SyncedCfg : null,
            Site = new Site { Name = $"ConfigViewer-{mac}" },
        });
        await db.SaveChangesAsync();
    }

    private static string InformJson(string cfgVersion) =>
        $$"""{"cfgversion":"{{cfgVersion}}","model":"USW-Aggregation","model_display":"USW-Aggregation","version":"6.5.59","ip":"198.51.100.46"}""";

    [Fact]
    public async Task GetConfig_ReturnsGeneratedIntent()
    {
        using var client = factory.CreateClient();
        await SeedDeviceAsync(ViewMac, "USW-Aggregation", DeviceState.Adopted, adopted: true);

        var response = await client.GetAsync($"/api/devices/{ViewMac}/config");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var systemCfg = body.RootElement.GetProperty("systemCfg").GetString()!;
        Assert.Contains("unifi.version=10.6.106", systemCfg);
        // The switchport section rides along only when the device has port
        // overrides (covered in ProvisionFlowTests); a baseline push has none.
        Assert.True(body.RootElement.TryGetProperty("switchportCfg", out _));
    }

    [Fact]
    public async Task GetConfig_UnknownModel_422()
    {
        using var client = factory.CreateClient();
        await SeedDeviceAsync(UnknownMac, "UFO-9000", DeviceState.Adopted, adopted: true);

        var response = await client.GetAsync($"/api/devices/{UnknownMac}/config");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("UFO-9000", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Push_RejectsMalformed_AndUnadopted()
    {
        using var client = factory.CreateClient();
        await SeedDeviceAsync(MalformedMac, "USW-Aggregation", DeviceState.Adopted, adopted: true);
        await SeedDeviceAsync(PendingMac, "USW-Aggregation", DeviceState.Pending, adopted: false);

        var malformed = await client.PostAsJsonAsync($"/api/devices/{MalformedMac}/config/push",
            new { systemCfg = "this line has no equals sign" });
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);

        var unadopted = await client.PostAsJsonAsync($"/api/devices/{PendingMac}/config/push",
            new { systemCfg = "system.analytics=disabled" });
        Assert.Equal(HttpStatusCode.Conflict, unadopted.StatusCode);
    }

    [Fact]
    public async Task Push_QueuesEditedText_Verbatim()
    {
        using var client = factory.CreateClient();
        await SeedDeviceAsync(PushMac, "USW-Aggregation", DeviceState.Adopted, adopted: true);

        const string custom = "# hand-edited\nsystem.analytics=disabled\ncustom.flag=1";
        var queued = await client.PostAsJsonAsync($"/api/devices/{PushMac}/config/push", new { systemCfg = custom });
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);

        // In-sync inform: the machine noops, then the queued push preempts
        // with exactly the edited text.
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(PushMac, InformJson(SyncedCfg), authKey: OwnAuthKey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var pushed = await InformFixtures.DecryptResponseAsync(response, OwnAuthKey);
        Assert.Equal("setparam", pushed.RootElement.GetProperty("_type").GetString());
        Assert.Equal(custom, pushed.RootElement.GetProperty("system_cfg").GetString());
    }

    [Fact]
    public async Task SupportedModels_ReturnsCatalog()
    {
        using var client = factory.CreateClient();
        var models = await client.GetFromJsonAsync<JsonElement>("/api/supported-models");
        var byModel = models.EnumerateArray().ToDictionary(m => m.GetProperty("model").GetString()!);

        Assert.Equal("Switch", byModel["USW-Aggregation"].GetProperty("kind").GetString());
        Assert.Equal(8, byModel["USW-Aggregation"].GetProperty("ports").GetInt32());
        Assert.Equal("Switch (ESP32)", byModel["USM25G8P"].GetProperty("kind").GetString());
        Assert.Equal("Access point", byModel["U7-Pro-XG"].GetProperty("kind").GetString());
        Assert.Equal(3, byModel["U7-Pro-XG"].GetProperty("radios").GetInt32());
        // Aliases ride along so the popup can match what a device reports.
        Assert.Contains("U7-Pro-XG-B",
            byModel["U7-Pro-XG"].GetProperty("reportedAs").EnumerateArray().Select(a => a.GetString()));
    }
}
