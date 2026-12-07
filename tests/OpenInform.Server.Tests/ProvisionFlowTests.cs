using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

/// <summary>
/// The provision cycle of docs/protocol/06-config-push.md end to end:
/// adopt queues the initial push, the next routine inform carries a setparam
/// with system_cfg (plus the separate switchport section on fastapply
/// switches when port overrides exist), and the device informing back with
/// the new cfgversion clears the drift so informs go back to noop.
/// Distinct MACs per test: the class shares one factory and database.
/// </summary>
public class ProvisionFlowTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    private const string PushMac = "245a4c100047";
    private const string ForceMac = "245a4c100058";
    private const string LateMac = "245a4c1000e0";

    private const string AggregationInform =
        """{"cfgversion":"dddddddddddddddd","model":"USL8A","model_display":"USW-Aggregation","version":"6.5.59.14777","ip":"198.51.100.43"}""";

    private static string InformWith(string cfgVersion) =>
        $$"""{"cfgversion":"{{cfgVersion}}","model":"USL8A","model_display":"USW-Aggregation"}""";

    private async Task<Device?> FindDeviceAsync(string mac)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        return await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.MAC == mac);
    }

    /// <summary>Runs the doc-05 adopt flow up to the adoption setparam and returns the minted authkey/cfgversion.</summary>
    private static async Task<(string AuthKey, string CfgVersion)> AdoptAsync(
        HttpClient client, string macHex, string macColon)
    {
        var first = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, AggregationInform)));
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);

        var adopt = await client.PostAsync($"/api/devices/{macColon}/adopt", content: null);
        Assert.Equal(HttpStatusCode.Accepted, adopt.StatusCode);

        var second = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, AggregationInform)));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        using var setparam = await InformFixtures.DecryptResponseAsync(second, InformCrypto.DefaultAuthKey);
        Assert.Equal("setparam", setparam.RootElement.GetProperty("_type").GetString());
        var mgmtCfg = InformFixtures.ParseMgmtCfg(setparam.RootElement.GetProperty("mgmt_cfg").GetString()!);
        return (mgmtCfg["authkey"], mgmtCfg["cfgversion"]);
    }

    private static async Task<JsonDocument> InformAsync(
        HttpClient client, string macHex, string authKey, string cfgVersion)
    {
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(macHex, InformWith(cfgVersion), authKey: authKey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await InformFixtures.DecryptResponseAsync(response, authKey);
    }

    [Fact]
    public async Task InitialProvision_DriftPushThenAckThenNoop()
    {
        using var client = factory.CreateClient();

        var adopt = await client.PostAsync("/api/devices/24:5a:4c:10:00:47/adopt", content: null);
        // Device is pending but has not informed yet: 404 from the endpoint is
        // not expected here because the adopt helper below informs first.
        Assert.Equal(HttpStatusCode.NotFound, adopt.StatusCode);

        var (authKey, adoptionCfgVersion) = await AdoptAsync(client, PushMac, "24:5a:4c:10:00:47");

        // The adopt click already queued the initial push; the inform that
        // completes adoption carries it (identity came from the inform payload).
        var pending = await FindDeviceAsync(PushMac);
        Assert.NotNull(pending);
        Assert.Equal("USL8A", pending.Model);
        Assert.Equal("USW-Aggregation", pending.ModelDisplay);
        Assert.True(pending.ProvisionPending);

        using var push = await InformAsync(client, PushMac, authKey, adoptionCfgVersion);
        Assert.Equal("setparam", push.RootElement.GetProperty("_type").GetString());
        var systemCfg = push.RootElement.GetProperty("system_cfg").GetString()!;
        Assert.Contains("switch.port.8.name=SFP+ 8", systemCfg);
        Assert.Contains("switch.managementvlan=1", systemCfg);
        // No port overrides: no switchport section on the wire.
        Assert.False(push.RootElement.TryGetProperty("switchport", out _));
        var pushCfgVersion = push.RootElement.GetProperty("cfgversion").GetString()!;
        Assert.NotEqual(adoptionCfgVersion, pushCfgVersion);
        var mgmtCfg = InformFixtures.ParseMgmtCfg(push.RootElement.GetProperty("mgmt_cfg").GetString()!);
        Assert.Equal(ProvisionService.FastapplyCapability, mgmtCfg["capability"]);
        Assert.Equal(pushCfgVersion, mgmtCfg["cfgversion"]);

        var awaiting = await FindDeviceAsync(PushMac);
        Assert.NotNull(awaiting);
        Assert.True(awaiting.ProvisionPending);
        Assert.True(awaiting.ProvisionAckPending);
        Assert.Equal(pushCfgVersion, awaiting.CfgVersion);

        // The device informs back with the pushed cfgversion: ack, back to noop.
        using var noop = await InformAsync(client, PushMac, authKey, pushCfgVersion);
        Assert.Equal("noop", noop.RootElement.GetProperty("_type").GetString());

        var synced = await FindDeviceAsync(PushMac);
        Assert.NotNull(synced);
        Assert.False(synced.ProvisionPending);
        Assert.False(synced.ProvisionAckPending);

        // Stable: no new drift, no further pushes.
        using var stillNoop = await InformAsync(client, PushMac, authKey, pushCfgVersion);
        Assert.Equal("noop", stillNoop.RootElement.GetProperty("_type").GetString());
    }

    [Fact]
    public async Task LateAck_HoldsOffRepush_UntilDeviceCatchesUp()
    {
        using var client = factory.CreateClient();
        var (authKey, adoptionCfgVersion) = await AdoptAsync(client, LateMac, "24:5a:4c:10:00:e0");

        using var push = await InformAsync(client, LateMac, authKey, adoptionCfgVersion);
        Assert.Equal("setparam", push.RootElement.GetProperty("_type").GetString());
        var pushCfgVersion = push.RootElement.GetProperty("cfgversion").GetString()!;

        // Real devices apply asynchronously: the next inform still reports
        // the pre-push cfgversion. That must NOT mint a fresh one - otherwise
        // the reported value stays one push behind forever and the loop never
        // converges (observed on hardware 2026-09-21).
        using var applying = await InformAsync(client, LateMac, authKey, adoptionCfgVersion);
        Assert.Equal("noop", applying.RootElement.GetProperty("_type").GetString());

        var waiting = await FindDeviceAsync(LateMac);
        Assert.NotNull(waiting);
        Assert.True(waiting.ProvisionAckPending);
        Assert.Equal(pushCfgVersion, waiting.CfgVersion);

        // The device catches up and reports the pushed cfgversion: ack, sync.
        using var caughtUp = await InformAsync(client, LateMac, authKey, pushCfgVersion);
        Assert.Equal("noop", caughtUp.RootElement.GetProperty("_type").GetString());

        var synced = await FindDeviceAsync(LateMac);
        Assert.NotNull(synced);
        Assert.False(synced.ProvisionPending);
        Assert.False(synced.ProvisionAckPending);
    }

    [Fact]
    public async Task ForceProvision_RepushesWithSwitchportSection()
    {
        using var client = factory.CreateClient();
        var (authKey, adoptionCfgVersion) = await AdoptAsync(client, ForceMac, "24:5a:4c:10:00:58");

        // Land the initial push and ack it, so the device starts in sync.
        string pushCfgVersion;
        using (var push = await InformAsync(client, ForceMac, authKey, adoptionCfgVersion))
        {
            Assert.Equal("setparam", push.RootElement.GetProperty("_type").GetString());
            pushCfgVersion = push.RootElement.GetProperty("cfgversion").GetString()!;
        }
        using (var noop = await InformAsync(client, ForceMac, authKey, pushCfgVersion))
            Assert.Equal("noop", noop.RootElement.GetProperty("_type").GetString());

        // Give the device a port override (per-port VLAN lives in the
        // switchport section on fastapply switches, not in system_cfg).
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var device = await db.Devices.SingleAsync(d => d.MAC == ForceMac);
            device.PortOverridesJson = """[{"portIdx":3,"nativeVlanId":100,"profile":"FixtureProfile"}]""";
            await db.SaveChangesAsync();
        }

        var provision = await client.PostAsync("/api/devices/24:5a:4c:10:00:58/provision", content: null);
        Assert.Equal(HttpStatusCode.Accepted, provision.StatusCode);
        using (var body = await JsonDocument.ParseAsync(await provision.Content.ReadAsStreamAsync()))
            Assert.True(body.RootElement.GetProperty("provisionQueued").GetBoolean());

        // Next inform carries the re-push, switchport section included.
        using var repush = await InformAsync(client, ForceMac, authKey, pushCfgVersion);
        Assert.Equal("setparam", repush.RootElement.GetProperty("_type").GetString());
        var switchport = repush.RootElement.GetProperty("switchport").GetString()!;
        Assert.Contains("switchport.port.3.native=100", switchport);
        Assert.Contains("switchport.port.3.profile=FixtureProfile", switchport);
        var repushCfgVersion = repush.RootElement.GetProperty("cfgversion").GetString()!;
        Assert.NotEqual(pushCfgVersion, repushCfgVersion);

        using var acked = await InformAsync(client, ForceMac, authKey, repushCfgVersion);
        Assert.Equal("noop", acked.RootElement.GetProperty("_type").GetString());
    }

    [Fact]
    public async Task Recompute_KeepsCurrentCfgVersion_UntilPushIsBuilt()
    {
        // Invariant: RecomputeAsync must not mint the cfgversion early. The
        // adoption machine reads reported == stored cfgversion as "adoption
        // setparam applied"; an early mint would fake that agreement before
        // any push went out (breaks adoption, incl. key-import move-ins).
        const string mac = "245a4c1000f1";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            db.Devices.Add(new Device
            {
                MAC = mac,
                Model = "USW-Aggregation",
                State = DeviceState.Adopted,
                AdoptedAt = DateTime.UtcNow,
                CfgVersion = "origcfgver000001",
                Site = new Site { Name = $"RecomputeKeeps-{mac}" },
            });
            await db.SaveChangesAsync();
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var provision = scope.ServiceProvider.GetRequiredService<ProvisionService>();
            var device = await db.Devices.SingleAsync(d => d.MAC == mac);
            await provision.RecomputeAsync(device);
            Assert.True(device.ProvisionPending);
            Assert.NotNull(device.LastPushedSystemCfg);
            Assert.Equal("origcfgver000001", device.CfgVersion);
        }
    }

    [Fact]
    public async Task ProvisionEndpoint_UnknownMac_Returns404()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/api/devices/ff:ff:ff:ff:ff:ff/provision", content: null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
