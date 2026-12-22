using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Tests;

public class UplinkEventTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Fact]
    public async Task AcquiredLease_IsIdempotentAndMovesInformUrl()
    {
        var (mac, iface) = await SeedAsync(10);
        using var client = factory.CreateUnauthenticatedClient();
        var json = LeaseJson(iface, 1, "198.51.100.10", "198.51.100.1");

        using var first = await UplinkEventTestClient.PostAsync(client, json, "event-10-a");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstBody = await JsonDocument.ParseAsync(await first.Content.ReadAsStreamAsync());
        Assert.False(firstBody.RootElement.GetProperty("duplicate").GetBoolean());

        string? pushedBeforeRetry;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var device = await db.Devices.FindAsync(10);
            pushedBeforeRetry = device!.LastPushedSystemCfg;
            Assert.True(device.ProvisionPending);
            Assert.False(device.ProvisionAckPending);
        }

        using var retry = await UplinkEventTestClient.PostAsync(client, json, "event-10-a");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        using var retryBody = await JsonDocument.ParseAsync(await retry.Content.ReadAsStreamAsync());
        Assert.True(retryBody.RootElement.GetProperty("duplicate").GetBoolean());

        using var changed = await UplinkEventTestClient.PostAsync(
            client, LeaseJson(iface, 2, "198.51.100.11", "198.51.100.1"), "event-10-a");
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        using var admin = factory.CreateClient();
        var status = await admin.GetAsync($"/api/devices/{mac}/uplink");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        var rawStatus = await status.Content.ReadAsStringAsync();
        Assert.DoesNotContain("fixture-password", rawStatus);
        Assert.DoesNotContain("fixture.apn", rawStatus);
        using var body = JsonDocument.Parse(rawStatus);
        Assert.Equal("http://198.51.100.10:8080/inform", body.RootElement.GetProperty("informUrl").GetString());
        Assert.Equal(1, body.RootElement.GetProperty("lease").GetProperty("generation").GetInt64());

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var verifyDevice = await verifyDb.Devices.FindAsync(10);
        Assert.Equal(pushedBeforeRetry, verifyDevice!.LastPushedSystemCfg);
        Assert.Equal(1, await verifyDb.UplinkEventDeliveries.CountAsync(d => d.InterfaceName == iface));
    }

    [Fact]
    public async Task StaleAndConflictingGenerations_AreRejected()
    {
        var (_, iface) = await SeedAsync(11, generation: 5);
        using var client = factory.CreateUnauthenticatedClient();

        using var stale = await UplinkEventTestClient.PostAsync(
            client, LeaseJson(iface, 4, "198.51.100.20", "198.51.100.1"), "event-11-stale");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        using var conflict = await UplinkEventTestClient.PostAsync(
            client, LeaseJson(iface, 5, "198.51.100.21", "198.51.100.1"), "event-11-conflict");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        Assert.Equal(0, await db.UplinkEventDeliveries.CountAsync(d => d.InterfaceName == iface));
    }

    [Fact]
    public async Task ExpiredLease_DoesNotChangeEndpointOrQueuePush()
    {
        var (mac, iface) = await SeedAsync(12, generation: 1);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var uplink = await db.DeviceUplinks.SingleAsync(u => u.DeviceId == 12);
            uplink.InformUrl = "http://198.51.100.20:8080/inform";
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateUnauthenticatedClient();
        using var expired = await UplinkEventTestClient.PostAsync(
            client, LeaseJson(iface, 2, "198.51.100.20", "198.51.100.1", "expired"), "event-12-expired");
        Assert.Equal(HttpStatusCode.OK, expired.StatusCode);

        using var admin = factory.CreateClient();
        using var status = await JsonDocument.ParseAsync(await admin.GetStreamAsync($"/api/devices/{mac}/uplink"));
        Assert.Equal("http://198.51.100.20:8080/inform", status.RootElement.GetProperty("informUrl").GetString());
        Assert.Equal("expired", status.RootElement.GetProperty("lease").GetProperty("event").GetString());
        Assert.False(status.RootElement.GetProperty("provisionPending").GetBoolean());
    }

    [Fact]
    public async Task RebindingInterface_ResetsLeaseAndDeferredEndpoint()
    {
        var (mac, _) = await SeedAsync(16, generation: 5);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var uplink = await db.DeviceUplinks.SingleAsync(u => u.DeviceId == 16);
            uplink.InformUrl = "http://198.51.100.20:8080/inform";
            uplink.PendingInformUrl = "http://198.51.100.21:8080/inform";
            await db.SaveChangesAsync();
        }

        using var admin = factory.CreateClient();
        var response = await admin.PutAsJsonAsync($"/api/devices/{mac}/uplink", new
        {
            boxId = UplinkTestData.BoxId,
            interfaceName = "eth160",
            apn = "fixture.apn",
            iccid = "00000000000000000000",
            authType = "PAP",
            pdpType = "IPv4v6",
            username = "fixture-user",
            password = "fixture-password",
            roaming = false,
            failoverTunnelAddress = "100.64.0.0",
            failoverTunnelNetmask = "255.255.255.254",
            recoveryInformUrl = OpenInformServerFactory.InformUrl,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var status = await JsonDocument.ParseAsync(await admin.GetStreamAsync($"/api/devices/{mac}/uplink"));
        Assert.Equal("eth160", status.RootElement.GetProperty("interfaceName").GetString());
        Assert.Equal(JsonValueKind.Null, status.RootElement.GetProperty("lease").ValueKind);
        Assert.Equal(JsonValueKind.Null, status.RootElement.GetProperty("pendingInformUrl").ValueKind);
        Assert.Equal(OpenInformServerFactory.InformUrl, status.RootElement.GetProperty("informUrl").GetString());
    }

    [Fact]
    public async Task Ipv6Lease_BuildsBracketedInformUrl()
    {
        var (mac, iface) = await SeedAsync(13);
        using var client = factory.CreateUnauthenticatedClient();
        var json = $$"""{"interface":"{{iface}}","address":"2001:db8::20","prefix_length":64,"gateway":"2001:db8::1","event":"acquired","generation":1}""";
        using var response = await UplinkEventTestClient.PostAsync(client, json, "event-13-v6");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var admin = factory.CreateClient();
        using var status = await JsonDocument.ParseAsync(await admin.GetStreamAsync($"/api/devices/{mac}/uplink"));
        Assert.Equal("http://[2001:db8::20]:8080/inform", status.RootElement.GetProperty("informUrl").GetString());
    }

    [Fact]
    public async Task InvalidPayload_Returns400WithoutRecordingDelivery()
    {
        var (_, iface) = await SeedAsync(14);
        using var client = factory.CreateUnauthenticatedClient();
        using var response = await UplinkEventTestClient.PostAsync(
            client, LeaseJson(iface, 1, "198.51.100.20", "198.51.100.1", prefixLength: 33), "event-14-invalid");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        Assert.Equal(0, await db.UplinkEventDeliveries.CountAsync(d => d.InterfaceName == iface));
    }

    [Fact]
    public async Task Authentication_RejectsBadSignaturesAndOldTimestamps()
    {
        var (_, iface) = await SeedAsync(15);
        using var client = factory.CreateUnauthenticatedClient();
        var json = LeaseJson(iface, 1, "198.51.100.20", "198.51.100.1");

        using var badSignature = await UplinkEventTestClient.PostAsync(
            client, json, "event-15-bad", signature: "sha256=" + new string('0', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, badSignature.StatusCode);

        using var stale = await UplinkEventTestClient.PostAsync(
            client, json, "event-15-old", timestamp: DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds());
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
    }

    [Fact]
    public async Task UnknownKeyAndSignedBoxMismatch_ReturnUnauthorized()
    {
        var (_, iface) = await SeedAsync(17);
        using var client = factory.CreateUnauthenticatedClient();
        var json = LeaseJson(iface, 1, "198.51.100.20", "198.51.100.1");

        using var unknown = await UplinkEventTestClient.PostAsync(
            client, json, "event-17-unknown", keyId: "unknown-key");
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        using var mismatch = await UplinkEventTestClient.PostAsync(
            client, json, "event-17-mismatch", signatureBoxId: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, mismatch.StatusCode);
    }

    private static string LeaseJson(
        string iface,
        long generation,
        string address,
        string gateway,
        string @event = "acquired",
        int prefixLength = 24) =>
        $$"""{"box_id":"{{UplinkTestData.BoxId}}","interface":"{{iface}}","address":"{{address}}","prefix_length":{{prefixLength}},"gateway":"{{gateway}}","event":"{{@event}}","generation":{{generation}}}""";

    private async Task<(string Mac, string Interface)> SeedAsync(int id, long generation = 0)
    {
        factory.EnsureUplinkBox();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var mac = $"245a4c{id:x6}";
        var iface = $"eth{id}";
        db.Devices.Add(new Device
        {
            Id = id,
            MAC = mac,
            Model = "U5GMAXO",
            ModelDisplay = "U5G-Max-Outdoor",
            State = DeviceState.Adopted,
            AdoptedAt = DateTime.UtcNow,
            AuthkeyHex = new string('0', 32),
            Site = new Site { Name = $"Event test {id}" },
        });
        db.DeviceUplinks.Add(new DeviceUplink
        {
            DeviceId = id,
            BoxId = UplinkTestData.BoxId,
            InterfaceName = iface,
            DesiredMode = MobileNetworkModes.PrimaryInternet,
            AcknowledgedMode = MobileNetworkModes.PrimaryInternet,
            FailoverTunnelAddress = "100.64.0.0",
            FailoverTunnelNetmask = "255.255.255.254",
            InformUrl = OpenInformServerFactory.InformUrl,
            RecoveryInformUrl = OpenInformServerFactory.InformUrl,
            LastGeneration = generation,
            LeaseAddress = generation == 0 ? null : "198.51.100.20",
            LeasePrefixLength = generation == 0 ? null : 24,
            LeaseGateway = generation == 0 ? null : "198.51.100.1",
            LeaseEvent = generation == 0 ? null : "acquired",
            LastEventBodySha256 = generation == 0 ? null : Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(LeaseJson(iface, generation, "198.51.100.20", "198.51.100.1")))),
            Apn = "fixture.apn",
            AuthType = "PAP",
            PdpType = "IPv4v6",
            Username = "fixture-user",
            Password = "fixture-password",
        });
        await db.SaveChangesAsync();
        return (mac, iface);
    }
}
