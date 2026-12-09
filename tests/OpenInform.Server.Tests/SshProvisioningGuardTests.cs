using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services;
using OpenInform.Server.Services.SshHardening;

namespace OpenInform.Server.Tests;

public class SshProvisioningGuardTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Fact]
    public async Task HardenedDevice_RejectsManualPushAndSkipsRecompute()
    {
        const string mac = "245a4c10ee01";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var user = new ControllerUser
            {
                Username = "ssh-guard-test",
                PasswordHash = "not-used-by-this-test",
                Role = ControllerUserRoles.SecurityAdmin,
            };
            var device = new Device
            {
                MAC = mac,
                Site = new Site { Name = "SSH guard test" },
                Model = "TESTDROP",
                FirmwareVersion = "1.0.0",
                AdoptedAt = DateTime.UtcNow,
                ProvisionPending = true,
                ProvisionAckPending = true,
                LastPushedSystemCfg = "sshd.auth.passwd=enabled\n",
            };
            db.Add(user);
            db.Add(device);
            db.Add(new SshHardeningJob
            {
                Device = device,
                RequestedByUser = user,
                State = SshHardeningStates.Succeeded,
                CurrentStep = SshHardeningSteps.VerifyHardenedAccess,
                RecoveryPublicKey = "test-public-key",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                CompletedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/devices/24:5a:4c:10:ee:01/config/push",
            new { systemCfg = "sshd.auth.passwd=enabled\n" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var device = await db.Devices.SingleAsync(item => item.MAC == mac);
            var provision = scope.ServiceProvider.GetRequiredService<ProvisionService>();
            await provision.RecomputeAsync(device);
            await db.SaveChangesAsync();
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var device = await db.Devices.AsNoTracking().SingleAsync(item => item.MAC == mac);
            Assert.False(device.ProvisionPending);
            Assert.False(device.ProvisionAckPending);
            Assert.Null(device.LastPushedSystemCfg);
        }
    }
}
