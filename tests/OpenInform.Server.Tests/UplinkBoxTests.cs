using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

public class UplinkBoxTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Fact]
    public async Task LegacyAutomation_CannotEnrollWithoutStepUp()
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/uplink-boxes", new
        {
            name = "Forbidden enrollment",
            eventUrl = UplinkTestData.EventUrl,
        });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task EnrollmentRotationRevocationDisable_AndScopedReplay_WorkTogether()
    {
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var boxes = scope.ServiceProvider.GetRequiredService<UplinkBoxService>();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();

        var created = await boxes.CreateAsync(
            new UplinkBoxEnrollmentRequest("Second test box", UplinkTestData.EventUrl), CancellationToken.None);
        Assert.Null(created.Result.Error);
        var enrollment = created.Enrollment!;
        var stored = await db.UplinkBoxKeys.SingleAsync(
            k => k.BoxId == enrollment.BoxId && k.KeyId == enrollment.KeyId);
        Assert.NotEqual(enrollment.Secret, stored.ProtectedSecret);
        Assert.Equal(enrollment.Secret, protector.Unprotect(stored.ProtectedSecret));

        var rotated = await boxes.RotateAsync(enrollment.BoxId, CancellationToken.None);
        Assert.Null(rotated.Result.Error);
        var replacement = rotated.Enrollment!;
        Assert.NotEqual(enrollment.KeyId, replacement.KeyId);
        Assert.NotEqual(enrollment.Secret, replacement.Secret);
        Assert.Equal(UplinkBoxService.Retiring, (await db.UplinkBoxKeys.SingleAsync(
            k => k.BoxId == enrollment.BoxId && k.KeyId == enrollment.KeyId)).State);

        await SeedDeviceAsync(db, 30, enrollment.BoxId, "eth30");
        await SeedDeviceAsync(db, 31, UplinkTestData.BoxId, "eth31");
        using var events = factory.CreateUnauthenticatedClient();
        var body = LeaseJson(enrollment.BoxId, "eth30", 1);
        using (var first = await UplinkEventTestClient.PostAsync(
                   events, body, "shared-delivery", secret: enrollment.Secret, keyId: enrollment.KeyId))
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using (var retryAfterRotation = await UplinkEventTestClient.PostAsync(
                   events, body, "shared-delivery", secret: replacement.Secret, keyId: replacement.KeyId))
        {
            Assert.Equal(HttpStatusCode.OK, retryAfterRotation.StatusCode);
            using var response = await JsonDocument.ParseAsync(await retryAfterRotation.Content.ReadAsStreamAsync());
            Assert.True(response.RootElement.GetProperty("duplicate").GetBoolean());
        }
        var replacementKey = await db.UplinkBoxKeys.SingleAsync(
            k => k.BoxId == replacement.BoxId && k.KeyId == replacement.KeyId);
        await db.Entry(replacementKey).ReloadAsync();
        Assert.NotNull(replacementKey.LastUsedAt);

        using (var otherBox = await UplinkEventTestClient.PostAsync(
                   events, LeaseJson(UplinkTestData.BoxId, "eth31", 1), "shared-delivery"))
            Assert.Equal(HttpStatusCode.OK, otherBox.StatusCode);

        Assert.Equal(StatusCodes.Status200OK,
            (await boxes.RevokeAsync(enrollment.BoxId, enrollment.KeyId, CancellationToken.None)).StatusCode);
        using (var revoked = await UplinkEventTestClient.PostAsync(
                   events, LeaseJson(enrollment.BoxId, "eth30", 2), "revoked-delivery",
                   secret: enrollment.Secret, keyId: enrollment.KeyId))
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

        using (var active = await UplinkEventTestClient.PostAsync(
                   events, LeaseJson(enrollment.BoxId, "eth30", 2), "active-delivery",
                   secret: replacement.Secret, keyId: replacement.KeyId))
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);

        Assert.Equal(StatusCodes.Status200OK,
            (await boxes.DisableAsync(enrollment.BoxId, CancellationToken.None)).StatusCode);
        using (var disabled = await UplinkEventTestClient.PostAsync(
                   events, LeaseJson(enrollment.BoxId, "eth30", 3), "disabled-delivery",
                   secret: replacement.Secret, keyId: replacement.KeyId))
            Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);

        var metadata = JsonSerializer.Serialize(await boxes.ListAsync(CancellationToken.None));
        Assert.DoesNotContain(enrollment.Secret, metadata);
        Assert.DoesNotContain(replacement.Secret, metadata);
        Assert.DoesNotContain("ProtectedSecret", metadata);
    }

    private static string LeaseJson(Guid boxId, string iface, int generation) =>
        $$"""{"box_id":"{{boxId}}","interface":"{{iface}}","address":"198.51.100.20","prefix_length":24,"gateway":"198.51.100.1","event":"acquired","generation":{{generation}}}""";

    private static async Task SeedDeviceAsync(OpenInformDbContext db, int id, Guid boxId, string iface)
    {
        db.Devices.Add(new Device
        {
            Id = id,
            MAC = $"245a4c{id:x6}",
            Model = "U5GMAXO",
            ModelDisplay = "U5G-Max-Outdoor",
            State = DeviceState.Adopted,
            AdoptedAt = DateTime.UtcNow,
            AuthkeyHex = new string('0', 32),
            Site = new Site { Name = $"Box test {id}" },
        });
        db.DeviceUplinks.Add(new DeviceUplink
        {
            DeviceId = id,
            BoxId = boxId,
            InterfaceName = iface,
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
    }
}
