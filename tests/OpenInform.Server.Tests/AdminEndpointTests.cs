using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Inform;
using OpenInform.Data;

namespace OpenInform.Server.Tests;

/// <summary>The admin read API and the Adopt action (no auth yet by design).</summary>
public class AdminEndpointTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    private const string Mac = "245a4c100047";
    private const string AdoptTargetMac = "245a4c100058";

    [Fact]
    public async Task DevicesList_AndGetByMac_ShowPendingDeviceWithState()
    {
        using var client = factory.CreateClient();
        // Seed a pending device through the real inform path.
        var inform = InformFixtures.BuildInform(Mac, """{"cfgversion":"dddddddddddddddd","model":"USW-Flex"}""");
        var informResponse = await client.PostAsync("/inform", InformFixtures.InformContent(inform));
        Assert.Equal(HttpStatusCode.NotFound, informResponse.StatusCode);

        using var list = JsonDocument.Parse(await client.GetStringAsync("/api/devices"));
        var entry = list.RootElement.EnumerateArray().Single(d => d.GetProperty("mac").GetString() == Mac);
        Assert.Equal("Pending", entry.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.String, entry.GetProperty("lastInformAt").ValueKind);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var expectedSiteId = db.Devices.Single(device => device.MAC == Mac).SiteId;
        Assert.Equal(expectedSiteId, entry.GetProperty("siteId").GetInt32());

        // MAC in the path accepts separators and case differences.
        using var single = JsonDocument.Parse(await client.GetStringAsync("/api/devices/24:5A:4C:10:00:47"));
        Assert.Equal(Mac, single.RootElement.GetProperty("mac").GetString());
        Assert.Equal("Pending", single.RootElement.GetProperty("state").GetString());
        Assert.Equal(expectedSiteId, single.RootElement.GetProperty("siteId").GetInt32());
    }

    [Fact]
    public async Task GetDevice_UnknownMac_Returns404()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/devices/aabbcc100060");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetDevice_MalformedMac_Returns400()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/devices/not-a-mac");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Adopt_UnknownMac_Returns404()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/api/devices/aabbcc100061/adopt", content: null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Adopt_KnownDevice_Returns202AndOpensAdoptingWindow()
    {
        using var client = factory.CreateClient();
        var inform = InformFixtures.BuildInform(AdoptTargetMac, """{"cfgversion":"eeeeeeeeeeeeeeee","model":"USW-Flex"}""");
        await client.PostAsync("/inform", InformFixtures.InformContent(inform));

        var response = await client.PostAsync($"/api/devices/{AdoptTargetMac}/adopt", content: null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(AdoptTargetMac, json.RootElement.GetProperty("mac").GetString());
        Assert.Equal("Adopting", json.RootElement.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.String, json.RootElement.GetProperty("adoptingDeadline").ValueKind);
    }

    [Fact]
    public async Task InformHostname_SeedsName_RenameWins()
    {
        using var client = factory.CreateClient();
        const string mac = "245a4c100079";

        // The device-reported hostname becomes the initial name.
        var inform = InformFixtures.BuildInform(mac,
            """{"cfgversion":"ffffffffffffffff","model":"USW-Flex","hostname":"access-1"}""");
        await client.PostAsync("/inform", InformFixtures.InformContent(inform));
        using (var seeded = JsonDocument.Parse(await client.GetStringAsync($"/api/devices/{mac}")))
            Assert.Equal("access-1", seeded.RootElement.GetProperty("name").GetString());

        // A rename through the API replaces it...
        var rename = await client.PutAsync($"/api/devices/{mac}/name",
            JsonContent.Create(new { name = "Warehouse switch" }));
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        using (var renamed = JsonDocument.Parse(await client.GetStringAsync($"/api/devices/{mac}")))
            Assert.Equal("Warehouse switch", renamed.RootElement.GetProperty("name").GetString());

        // ...and later informs must not clobber the rename.
        var again = InformFixtures.BuildInform(mac,
            """{"cfgversion":"ffffffffffffffff","model":"USW-Flex","hostname":"access-1"}""");
        await client.PostAsync("/inform", InformFixtures.InformContent(again));
        using var after = JsonDocument.Parse(await client.GetStringAsync($"/api/devices/{mac}"));
        Assert.Equal("Warehouse switch", after.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Rename_UnknownMac_Returns404()
    {
        using var client = factory.CreateClient();
        var response = await client.PutAsync("/api/devices/aabbcc100062/name",
            JsonContent.Create(new { name = "x" }));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
