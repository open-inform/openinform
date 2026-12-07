using System.Text.Json.Nodes;
using OpenInform.Data.Entities;
using OpenInform.NetBox;
using Xunit;

namespace OpenInform.NetBox.Tests;

public class NetBoxReconcilerTests
{
    private static NetBoxSnapshot Sample() => new(
    [
        new SiteSnapshot(1, "HQ", "headquarters",
            Devices:
            [
                new DeviceSnapshot("1c6a1b100036", "agg-sw", "USW-Aggregation", "USW Aggregation", "6.5.59", "198.51.100.44", DeviceState.Adopted),
                new DeviceSnapshot("aabbcc10002f", null, "U7-Pro-XG", null, "1.0.1", null, DeviceState.Pending),
            ],
            Vlans:
            [
                new VlanSnapshot(100, "FixtureVLAN100", "192.0.2.0/24", "lab"),
            ],
            Ssids:
            [
                new SsidSnapshot("FixtureSSID", WifiSecurity.Wpa2, 100, true, "2g,5g"),
            ]),
    ]);

    [Fact]
    public async Task FirstReconcile_CreatesEverythingTagged()
    {
        var api = new FakeNetBoxApi();
        var stats = await new NetBoxReconciler(api).ReconcileAsync(Sample(), CancellationToken.None);

        Assert.True(stats.Created >= 8);
        Assert.Single(api.Collections["dcim/sites"]);
        Assert.Equal(2, api.Collections["dcim/devices"].Count);
        Assert.Single(api.Collections["ipam/vlans"]);
        Assert.Single(api.Collections["ipam/prefixes"]);
        Assert.Single(api.Collections["wireless/wireless-lans"]);
        Assert.Single(api.Collections["ipam/ip-addresses"]); // only the device with an IP
        Assert.Single(api.Collections["dcim/manufacturers"]);
        Assert.Equal(2, api.Collections["dcim/device-types"].Count);
        Assert.All(api.Collections.SelectMany(c => c.Value), row =>
        {
            if (row.ContainsKey("custom_fields"))
                Assert.NotNull(row["custom_fields"]?["openinform_id"]);
        });
    }

    [Fact]
    public async Task SecondReconcile_IsIdempotent()
    {
        var api = new FakeNetBoxApi();
        await new NetBoxReconciler(api).ReconcileAsync(Sample(), CancellationToken.None);
        var stats = await new NetBoxReconciler(api).ReconcileAsync(Sample(), CancellationToken.None);

        Assert.Equal(0, stats.Created);
        Assert.Equal(0, stats.Updated);
        Assert.Equal(0, stats.Deleted);
        Assert.True(stats.Unchanged > 0);
    }

    [Fact]
    public async Task Drift_PatchesOnlyChangedObjects()
    {
        var api = new FakeNetBoxApi();
        await new NetBoxReconciler(api).ReconcileAsync(Sample(), CancellationToken.None);

        var changed = Sample() with
        {
            Sites = [Sample().Sites[0] with
            {
                Devices = [Sample().Sites[0].Devices[0] with { Name = "agg-sw-renamed" }, Sample().Sites[0].Devices[1]],
            }],
        };
        var stats = await new NetBoxReconciler(api).ReconcileAsync(changed, CancellationToken.None);

        Assert.Equal(0, stats.Created);
        // Two patches: the device itself, plus its IP address (dns_name tracks the device name).
        Assert.Equal(2, stats.Updated);
        var device = api.Collections["dcim/devices"].Single(o =>
            o["custom_fields"]!["openinform_id"]!.GetValue<string>() == "device:1c6a1b100036");
        Assert.Equal("agg-sw-renamed", device["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task RemovedSource_TaggedObjectIsSwept_ForeignUntouched()
    {
        var api = new FakeNetBoxApi();
        await new NetBoxReconciler(api).ReconcileAsync(Sample(), CancellationToken.None);

        // Foreign object: same collection, no tag, no cf - must survive.
        api.Collections["ipam/vlans"].Add(new JsonObject { ["id"] = 9999, ["vid"] = 55, ["name"] = "hand-made" });

        var empty = new NetBoxSnapshot([Sample().Sites[0] with { Devices = [], Vlans = [], Ssids = [] }]);
        var stats = await new NetBoxReconciler(api).ReconcileAsync(empty, CancellationToken.None);

        Assert.True(stats.Deleted >= 6); // devices, ip, vlan, prefix, ssid
        Assert.Empty(api.Collections["dcim/devices"]);
        Assert.Empty(api.Collections["wireless/wireless-lans"]);
        var vlans = api.Collections["ipam/vlans"];
        Assert.Single(vlans);
        Assert.Equal(9999, vlans[0]["id"]!.GetValue<int>()); // foreign row survives
        Assert.Single(api.Collections["dcim/sites"]); // site itself remains
    }

    [Fact]
    public async Task SsidVlan_LinksToSyncedVlan()
    {
        var api = new FakeNetBoxApi();
        await new NetBoxReconciler(api).ReconcileAsync(Sample(), CancellationToken.None);

        var ssid = api.Collections["wireless/wireless-lans"].Single();
        var vlan = api.Collections["ipam/vlans"].Single();
        Assert.Equal(vlan["id"]!.GetValue<int>(), ssid["vlan"]!.GetValue<int>());
        Assert.Equal("wpa-personal", ssid["auth_type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("USW-Aggregation", "Switch")]
    [InlineData("U7-Pro-XG", "Access Point")]
    [InlineData("UAP-AC-Pro", "Access Point")]
    [InlineData("UDM-SE", "Network Device")]
    [InlineData(null, "Network Device")]
    public void RoleFor_MapsModelFamilies(string? model, string expected)
        => Assert.Equal(expected, NetBoxReconciler.RoleFor(model));

    [Fact]
    public void Slug_NormalizesNames()
    {
        Assert.Equal("usw-aggregation", NetBoxReconciler.Slug("USW-Aggregation"));
        Assert.Equal("hq-site", NetBoxReconciler.Slug("HQ  Site"));
        Assert.Equal("fixturessid", NetBoxReconciler.Slug("FixtureSSID"));
    }
}
