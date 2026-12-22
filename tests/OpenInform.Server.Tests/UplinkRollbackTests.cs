using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

public class UplinkRollbackTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Fact]
    public async Task RollbackEvent_LatchesFailover_TimesOut_Acknowledges_AndRearms()
    {
        factory.EnsureUplinkBox();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var device = new Device
        {
            Id = 40,
            MAC = "245a4c400001",
            Model = "U5GMAXO",
            ModelDisplay = "U5G-Max-Outdoor",
            State = DeviceState.Adopted,
            AdoptedAt = DateTime.UtcNow,
            AuthkeyHex = new string('0', 32),
            Site = new Site { Name = "Rollback test" },
        };
        db.Devices.Add(device);
        db.DeviceUplinks.Add(new DeviceUplink
        {
            DeviceId = device.Id,
            BoxId = UplinkTestData.BoxId,
            InterfaceName = "eth40",
            DesiredMode = MobileNetworkModes.PrimaryInternet,
            AcknowledgedMode = MobileNetworkModes.PrimaryInternet,
            FailoverTunnelAddress = "100.64.0.0",
            FailoverTunnelNetmask = "255.255.255.254",
            InformUrl = OpenInformServerFactory.InformUrl,
            RecoveryInformUrl = OpenInformServerFactory.InformUrl,
            Apn = "fixture.apn",
            AuthType = "PAP",
            PdpType = "IPv4v6",
        });
        await db.SaveChangesAsync();

        using var events = factory.CreateUnauthenticatedClient();
        using (var rollback = await UplinkEventTestClient.PostAsync(
                   events, LeaseJson("rollback", 4, "health_check_failed"), "rollback-40"))
            Assert.Equal(HttpStatusCode.OK, rollback.StatusCode);

        var uplink = await db.DeviceUplinks.Include(u => u.Device)
            .SingleAsync(u => u.DeviceId == device.Id);
        await db.Entry(uplink).ReloadAsync();
        await db.Entry(device).ReloadAsync();
        Assert.True(uplink.RollbackRequired);
        Assert.False(uplink.RollbackAwaitingPriorAck);
        Assert.Equal("provisioning", uplink.RollbackState);
        Assert.Equal(4, uplink.RollbackGeneration);
        Assert.Equal("health_check_failed", uplink.RollbackReason);
        Assert.Equal(MobileNetworkModes.Failover, uplink.DesiredMode);
        Assert.Equal(OpenInformServerFactory.InformUrl, uplink.InformUrl);
        Assert.Null(uplink.PendingInformUrl);
        Assert.True(device.ProvisionPending);
        Assert.Contains("mbb.mode=failover", device.LastPushedSystemCfg);
        var failoverPush = device.LastPushedSystemCfg;

        using (var acquired = await UplinkEventTestClient.PostAsync(
                   events, LeaseJson("acquired", 5), "rollback-40-later-lease"))
            Assert.Equal(HttpStatusCode.OK, acquired.StatusCode);
        await db.Entry(uplink).ReloadAsync();
        await db.Entry(device).ReloadAsync();
        Assert.Equal(5, uplink.LastGeneration);
        Assert.Equal("198.51.100.20", uplink.LeaseAddress);
        Assert.Equal(OpenInformServerFactory.InformUrl, uplink.InformUrl);
        Assert.Equal(failoverPush, device.LastPushedSystemCfg);
        Assert.Equal("provisioning", uplink.RollbackState);

        uplink.RollbackRequestedAt = DateTime.UtcNow.AddMinutes(-20);
        await db.SaveChangesAsync();
        var uplinks = scope.ServiceProvider.GetRequiredService<UplinkService>();
        await uplinks.MarkRollbackTimeoutsAsync(CancellationToken.None);
        Assert.Equal("attention_required", uplink.RollbackState);
        Assert.NotNull(uplink.RollbackLastError);
        Assert.True(uplink.RollbackRequired);

        await uplinks.OnProvisionAcknowledgedAsync(device, CancellationToken.None);
        Assert.Equal("acknowledged", uplink.RollbackState);
        Assert.Equal(MobileNetworkModes.Failover, uplink.AcknowledgedMode);
        Assert.NotNull(uplink.RollbackAcknowledgedAt);
        Assert.Null(uplink.RollbackLastError);

        var rearmed = await uplinks.RearmAsync(device, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, rearmed.StatusCode);
        Assert.False(uplink.RollbackRequired);
        Assert.Equal("", uplink.RollbackState);
        Assert.Null(uplink.RollbackGeneration);
    }

    private static string LeaseJson(string @event, int generation, string? reason = null)
    {
        var reasonJson = reason is null ? "" : $",\"rollback_reason\":\"{reason}\"";
        return $$"""{"box_id":"{{UplinkTestData.BoxId}}","interface":"eth40","address":"198.51.100.20","prefix_length":24,"gateway":"198.51.100.1","event":"{{@event}}","generation":{{generation}}{{reasonJson}}}""";
    }
}
