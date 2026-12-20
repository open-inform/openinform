using System.Net;
using System.Text.Json;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Tests;

public sealed class PortProfileEndpointTests
{
    private const int SiteId = 1;
    private const int DeviceId = 1;

    [Fact]
    public async Task ProfileCrud_PersistsFullIntentAndRejectsDuplicateNames()
    {
        await using var host = await CreateHostAsync();
        using var created = await CreateProfile(host, "Edge", FullIntent());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await Json(created);
        var id = createdJson.RootElement.GetProperty("id").GetInt32();
        var intent = createdJson.RootElement.GetProperty("intent");
        Assert.Equal(2, intent.GetProperty("nativeVlanId").GetInt32());
        Assert.Equal([3, 4], intent.GetProperty("taggedVlanIds").EnumerateArray().Select(v => v.GetInt32()));
        Assert.Equal(5, intent.GetProperty("excludedVlanIds").EnumerateArray().Single().GetInt32());
        Assert.Equal(10000, intent.GetProperty("speedMbps").GetInt32());
        Assert.False(intent.GetProperty("autoneg").GetBoolean());
        Assert.True(intent.GetProperty("lldpMedTopologyNotify").GetBoolean());
        Assert.True(intent.GetProperty("portSecurity").GetBoolean());

        using var duplicate = await CreateProfile(host, "edge", FullIntent());
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var updated = await host.RequestAsync(HttpMethod.Put, $"/api/port-profiles/{id}", new
        {
            name = "Edge updated",
            intent = FullIntent() with { SpeedMbps = 1000 },
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var updatedJson = await Json(updated);
        Assert.Equal(1000, updatedJson.RootElement.GetProperty("intent").GetProperty("speedMbps").GetInt32());

        using var deleted = await host.RequestAsync(HttpMethod.Delete, $"/api/port-profiles/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var list = await host.RequestAsync(HttpMethod.Get, $"/api/port-profiles?siteId={SiteId}");
        using var listJson = await Json(list);
        Assert.Empty(listJson.RootElement.EnumerateArray());
    }

    [Fact]
    public async Task DeviceOverrides_ValidateModelAndProfilesAndPersist()
    {
        await using var host = await CreateHostAsync();
        using var created = await CreateProfile(host, "Edge", FullIntent());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var overrideBody = new { portIdx = 1, profile = "Edge", speedMbps = 10000, autoneg = false, isolation = true };
        using var saved = await host.RequestAsync(HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides",
            new[] { overrideBody });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var loaded = await host.RequestAsync(HttpMethod.Get, $"/api/devices/{DeviceId}/port-overrides");
        using var loadedJson = await Json(loaded);
        var port = loadedJson.RootElement.EnumerateArray().Single();
        Assert.Equal(1, port.GetProperty("portIdx").GetInt32());
        Assert.Equal("Edge", port.GetProperty("profile").GetString());
        Assert.Equal(10000, port.GetProperty("speedMbps").GetInt32());
        Assert.True(port.GetProperty("isolation").GetBoolean());

        using var duplicate = await host.RequestAsync(HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides",
            new[] { new { portIdx = 1 }, new { portIdx = 1 } });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        using var unknownProfile = await host.RequestAsync(HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides",
            new[] { new { portIdx = 1, profile = "Missing" } });
        Assert.Equal(HttpStatusCode.BadRequest, unknownProfile.StatusCode);
        using var unknownPort = await host.RequestAsync(HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides",
            new[] { new { portIdx = 99 } });
        Assert.Equal(HttpStatusCode.BadRequest, unknownPort.StatusCode);

        var id = CreatedId(created);
        using var referencedDelete = await host.RequestAsync(HttpMethod.Delete, $"/api/port-profiles/{id}");
        Assert.Equal(HttpStatusCode.Conflict, referencedDelete.StatusCode);
    }

    [Fact]
    public async Task InvalidIntent_IsRejectedBeforePersistence()
    {
        await using var host = await CreateHostAsync();
        object[] invalid =
        [
            new { nativeVlanId = 99 },
            new { nativeVlanId = 2, taggedVlanIds = new[] { 2 } },
            new { taggedVlanIds = new[] { 2, 2 } },
            new { excludedVlanIds = new[] { 99 } },
            new { speedMbps = 10000, autoneg = true },
            new { poeMode = "turbo" },
            new { nativeVlanId = 2, omitVlanMembership = true },
        ];
        for (var i = 0; i < invalid.Length; i++)
        {
            using var response = await CreateProfile(host, $"Invalid {i}", invalid[i]);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var list = await host.RequestAsync(HttpMethod.Get, $"/api/port-profiles?siteId={SiteId}");
        using var listJson = await Json(list);
        Assert.Empty(listJson.RootElement.EnumerateArray());
    }

    [Fact]
    public async Task Authentication_AllowsReadButLegacyKeyCannotWrite()
    {
        await using var host = await CreateHostAsync();
        using var anonymous = await host.RequestAsync(HttpMethod.Get, "/api/port-sites", includeCookie: false);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var legacyRead = await host.RequestAsync(HttpMethod.Get, "/api/port-sites",
            includeCookie: false, legacyKey: IdentityTestHost.LegacyKey);
        Assert.Equal(HttpStatusCode.OK, legacyRead.StatusCode);
        using var legacyWrite = await host.RequestAsync(HttpMethod.Post, $"/api/sites/{SiteId}/port-profiles",
            new { name = "Edge", intent = FullIntent() }, includeCookie: false,
            legacyKey: IdentityTestHost.LegacyKey);
        Assert.Equal(HttpStatusCode.Forbidden, legacyWrite.StatusCode);
        using var cookieRead = await host.RequestAsync(HttpMethod.Get, "/api/port-sites");
        Assert.Equal(HttpStatusCode.OK, cookieRead.StatusCode);
    }

    private static async Task<IdentityTestHost> CreateHostAsync()
    {
        var host = new IdentityTestHost();
        try
        {
            await host.BootstrapAsync();
            await host.LoginAsync();
            await host.SeedAsync(db =>
            {
                db.Sites.Add(new Site
                {
                    Id = SiteId,
                    Name = "Test site",
                    Networks = Enumerable.Range(2, 4)
                        .Select(vlan => new Network { Name = $"VLAN {vlan}", VlanId = vlan }).ToList(),
                });
                db.Devices.Add(new Device
                {
                    Id = DeviceId,
                    SiteId = SiteId,
                    MAC = "245a4c1000a1",
                    Model = "USW-Enterprise-24-PoE",
                });
            });
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static Task<HttpResponseMessage> CreateProfile(IdentityTestHost host, string name, object intent) =>
        host.RequestAsync(HttpMethod.Post, $"/api/sites/{SiteId}/port-profiles", new { name, intent });

    private static TestIntent FullIntent() => new()
    {
        NativeVlanId = 2,
        TaggedVlanIds = [3, 4],
        ExcludedVlanIds = [5],
        PoeMode = "auto",
        Enabled = true,
        Autoneg = false,
        SpeedMbps = 10000,
        Duplex = true,
        Isolation = true,
        Keepalive = false,
        StpPortMode = true,
        LldpMedEnabled = true,
        LldpMedTopologyNotify = true,
        PortSecurity = true,
        OmitVlanMembership = false,
    };

    private static async Task<JsonDocument> Json(HttpResponseMessage response) =>
        await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

    private static int CreatedId(HttpResponseMessage response)
    {
        var location = response.Headers.Location;
        Assert.NotNull(location);
        return int.Parse(location.ToString().Split('/')[^1]);
    }

    private sealed record TestIntent
    {
        public int NativeVlanId { get; init; }
        public int[] TaggedVlanIds { get; init; } = [];
        public int[] ExcludedVlanIds { get; init; } = [];
        public string? PoeMode { get; init; }
        public bool Enabled { get; init; }
        public bool Autoneg { get; init; }
        public int SpeedMbps { get; init; }
        public bool Duplex { get; init; }
        public bool Isolation { get; init; }
        public bool Keepalive { get; init; }
        public bool StpPortMode { get; init; }
        public bool LldpMedEnabled { get; init; }
        public bool LldpMedTopologyNotify { get; init; }
        public bool PortSecurity { get; init; }
        public bool OmitVlanMembership { get; init; }
    }
}
