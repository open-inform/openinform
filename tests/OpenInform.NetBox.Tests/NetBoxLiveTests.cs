using OpenInform.Data.Entities;
using OpenInform.NetBox;
using Xunit;

namespace OpenInform.NetBox.Tests;

/// <summary>
/// End-to-end reconcile against a real NetBox. Gated on env vars:
///   NETBOX_LIVE_URL   e.g. https://198.51.100.17:8443
///   NETBOX_LIVE_TOKEN API token
/// Creates only tagged objects under a synthetic site, then reconciles an
/// empty snapshot to prove the sweep removes them all.
/// </summary>
public class NetBoxLiveTests
{
    private static NetBoxOptions? LiveOptions()
    {
        var url = Environment.GetEnvironmentVariable("NETBOX_LIVE_URL");
        var token = Environment.GetEnvironmentVariable("NETBOX_LIVE_TOKEN");
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(token))
            return null;
        return new NetBoxOptions { BaseUrl = url, Token = token, TlsSkipVerify = true };
    }

    [Fact]
    public async Task LiveReconcile_CreateThenSweep()
    {
        var options = LiveOptions();
        if (options is null)
            return; // env not set: skip silently (unit runs stay hermetic)
        INetBoxApi api = NetBoxClient.Create(options);
        var reconciler = new NetBoxReconciler(api);

        // Clean slate: a previous run's leftovers must not skew the counts.
        await reconciler.ReconcileAsync(new NetBoxSnapshot([]), CancellationToken.None);

        var snapshot = new NetBoxSnapshot(
        [
            new SiteSnapshot(9901, "OpenInformSyncTest", "sync self-test, safe to delete",
                Devices:
                [
                    new DeviceSnapshot("02deadbeef01", "selftest-switch", "USW-Aggregation", "USW Aggregation", "6.5.59", "192.0.2.250", DeviceState.Adopted),
                ],
                Vlans: [new VlanSnapshot(999, "SelfTestVLAN", "192.0.2.0/24", "sync self-test")],
                Ssids: [new SsidSnapshot("SelfTestSSID", WifiSecurity.Wpa2, 999, true, "5g")]),
        ]);

        var createStats = await reconciler.ReconcileAsync(snapshot, CancellationToken.None);
        Assert.True(createStats.Created >= 6, $"expected creates, got {createStats}");

        // Verify objects landed with the ownership markers.
        var device = await api.FirstOrDefaultAsync("dcim/devices", "cf_openinform_id=device:02deadbeef01", CancellationToken.None);
        Assert.NotNull(device);
        Assert.Equal("selftest-switch", device!["name"]!.GetValue<string>());
        var ssid = await api.FirstOrDefaultAsync("wireless/wireless-lans", "cf_openinform_id=ssid:9901:SelfTestSSID", CancellationToken.None);
        Assert.NotNull(ssid);
        Assert.Equal("wpa-personal", ssid!["auth_type"]!["value"]!.GetValue<string>());

        // Second run is a no-op.
        var noop = await reconciler.ReconcileAsync(snapshot, CancellationToken.None);
        Assert.Equal(0, noop.Created);
        Assert.Equal(0, noop.Updated);

        // Empty snapshot sweeps every tagged object; the NetBox default site (untagged) survives.
        var sweep = await reconciler.ReconcileAsync(new NetBoxSnapshot([]), CancellationToken.None);
        Assert.True(sweep.Deleted >= 6, $"expected deletes, got {sweep}");
        Assert.Null(await api.FirstOrDefaultAsync("dcim/devices", "cf_openinform_id=device:02deadbeef01", CancellationToken.None));
        var sites = await api.ListAsync("dcim/sites", "tag=openinform-managed", CancellationToken.None);
        Assert.Empty(sites);
    }
}
