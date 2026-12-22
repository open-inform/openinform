using System.Net;
using System.Text.Json;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Tests;

public sealed class PortProfileEndpointTests
{
    private const int SiteId = 1;
    private const int DeviceId = 1;
    private const int EtherlightDeviceId = 2;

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
    public async Task MirrorOverrides_ValidateEffectiveIntentAndPersist()
    {
        await using var host = await CreateHostAsync();
        using var saved = await host.RequestAsync(HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides",
            new[] { new { portIdx = 23, opMode = "mirror", mirrorPort = 10 } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var loaded = await host.RequestAsync(HttpMethod.Get, $"/api/devices/{DeviceId}/port-overrides");
        using var loadedJson = await Json(loaded);
        var port = loadedJson.RootElement.EnumerateArray().Single();
        Assert.Equal("mirror", port.GetProperty("opMode").GetString());
        Assert.Equal(10, port.GetProperty("mirrorPort").GetInt32());

        object[] invalid =
        [
            new[] { new { portIdx = 1, opMode = "mirror" } },
            new[] { new { portIdx = 1, opMode = "mirror", mirrorPort = 1 } },
            new[] { new { portIdx = 1, opMode = "mirror", mirrorPort = 99 } },
            new[] { new { portIdx = 1, opMode = "mirror", mirrorPort = 10, nativeVlanId = 2 } },
            new[] { new { portIdx = 1, opMode = "mirror", mirrorPort = 10, enabled = false } },
            new[] { new { portIdx = 1, opMode = "aggregate", mirrorPort = 10 } },
            new[] { new { portIdx = 1, mirrorPort = 10 } },
            new object[]
            {
                new { portIdx = 1, opMode = "mirror", mirrorPort = 2 },
                new { portIdx = 2, enabled = false },
            },
            new object[]
            {
                new { portIdx = 1, opMode = "mirror", mirrorPort = 2 },
                new { portIdx = 2, opMode = "mirror", mirrorPort = 1 },
            },
        ];
        foreach (var request in invalid)
        {
            using var response = await host.RequestAsync(
                HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides", request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var profile = await CreateProfile(host, "Mirror source", new
        {
            nativeVlanId = 1,
            opMode = "mirror",
            mirrorPort = 10,
        });
        Assert.Equal(HttpStatusCode.Created, profile.StatusCode);
        using var inherited = await host.RequestAsync(HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides",
            new[] { new { portIdx = 23, profile = "Mirror source" } });
        Assert.Equal(HttpStatusCode.OK, inherited.StatusCode);

        using var selfProfile = await CreateProfile(host, "Self mirror", new
        {
            nativeVlanId = 1,
            opMode = "mirror",
            mirrorPort = 23,
        });
        Assert.Equal(HttpStatusCode.Created, selfProfile.StatusCode);
        using var inheritedSelf = await host.RequestAsync(HttpMethod.Put, $"/api/devices/{DeviceId}/port-overrides",
            new[] { new { portIdx = 23, profile = "Self mirror" } });
        Assert.Equal(HttpStatusCode.BadRequest, inheritedSelf.StatusCode);
    }

    [Fact]
    public async Task EtherlightOverrides_ValidatePersistAndReset()
    {
        await using var host = await CreateHostAsync();
        var path = $"/api/devices/{EtherlightDeviceId}/etherlight-colors";
        using var initial = await host.RequestAsync(HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        using var initialJson = await Json(initial);
        Assert.Equal(JsonValueKind.Null, initialJson.RootElement.GetProperty("colors").ValueKind);

        object[] colors =
        [
            new { slot = 2, id = 1, code = "FFFFFF" },
            new { slot = 1, id = 4, code = "5eff14" },
        ];
        using var saved = await host.RequestAsync(HttpMethod.Put, path, new { colors });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var loaded = await host.RequestAsync(HttpMethod.Get, path);
        using var loadedJson = await Json(loaded);
        var savedColors = loadedJson.RootElement.GetProperty("colors").EnumerateArray().ToArray();
        Assert.Equal([1, 2], savedColors.Select(color => color.GetProperty("slot").GetInt32()));
        Assert.Equal(4, savedColors[0].GetProperty("id").GetInt32());
        Assert.Equal("5eff14", savedColors[0].GetProperty("code").GetString());
        Assert.Equal("ffffff", savedColors[1].GetProperty("code").GetString());

        object[] invalid =
        [
            new { colors = new[] { new { slot = 0, id = 0, code = "ffffff" } } },
            new { colors = new[] { new { slot = 1, id = 5, code = "ffffff" } } },
            new { colors = new[] { new { slot = 1, id = 0, code = "fff" } } },
            new
            {
                colors = new[]
                {
                    new { slot = 1, id = 0, code = "ffffff" },
                    new { slot = 1, id = 1, code = "000000" },
                },
            },
        ];
        foreach (var request in invalid)
        {
            using var response = await host.RequestAsync(HttpMethod.Put, path, request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var unsupported = await host.RequestAsync(HttpMethod.Put,
            $"/api/devices/{DeviceId}/etherlight-colors", new { colors });
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        using var legacyWrite = await host.RequestAsync(HttpMethod.Put, path, new { colors },
            includeCookie: false, legacyKey: IdentityTestHost.LegacyKey);
        Assert.Equal(HttpStatusCode.Forbidden, legacyWrite.StatusCode);

        using var cleared = await host.RequestAsync(HttpMethod.Put, path, new { colors = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        using var clearedJson = await Json(cleared);
        Assert.Empty(clearedJson.RootElement.GetProperty("colors").EnumerateArray());
        using var inherited = await host.RequestAsync(HttpMethod.Put, path, new { colors = (object?)null });
        Assert.Equal(HttpStatusCode.OK, inherited.StatusCode);
        using var inheritedJson = await Json(inherited);
        Assert.Equal(JsonValueKind.Null, inheritedJson.RootElement.GetProperty("colors").ValueKind);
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
                db.Devices.Add(new Device
                {
                    Id = EtherlightDeviceId,
                    SiteId = SiteId,
                    MAC = "245a4c1000a2",
                    Model = "ECSAGG",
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
