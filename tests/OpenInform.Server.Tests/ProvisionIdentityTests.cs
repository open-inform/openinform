using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

/// <summary>
/// The unifi.* identity header of a pushed system_cfg must look like a real
/// controller's (docs/protocol/11-system-cfg.md): version is the
/// advertised UniFi version, anonymous ids are uuids with reporterid
/// repeating the controller id, siteid is 24 hex, and unifi.key /
/// switch.wevent.key carry a stable, never-empty 32-hex secret.
/// </summary>
public class ProvisionIdentityTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    private const string NoKeyMac = "245a4c100079";
    private const string OwnKeyMac = "245a4c10007a";
    private const string HeaderMac = "245a4c10007b";
    private const string OwnAuthKey = "0123456789abcdef0123456789abcdef";

    private async Task<Device> SeedDeviceAsync(string mac, string? authKey)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var site = new Site { Name = $"IdentityTest-{mac}" };
        var device = new Device
        {
            MAC = mac,
            Model = "USW-Aggregation",
            State = DeviceState.Adopted,
            AdoptedAt = DateTime.UtcNow,
            AuthkeyHex = authKey,
            Site = site,
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        return device;
    }

    private async Task<Dictionary<string, string>> RecomputeAndParseAsync(string mac)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var provision = scope.ServiceProvider.GetRequiredService<ProvisionService>();
        var device = await db.Devices.SingleAsync(d => d.MAC == mac);
        await provision.RecomputeAsync(device);
        await db.SaveChangesAsync();

        using var push = JsonDocument.Parse(device.LastPushedSystemCfg!);
        var systemCfg = push.RootElement.GetProperty("systemCfg").GetString()!;
        return systemCfg
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith('#'))
            .Select(l => l.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .GroupBy(parts => parts[0])
            .ToDictionary(g => g.Key, g => g.First()[1]);
    }

    private static bool IsHex(string value, int length) =>
        value.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    [Fact]
    public async Task UnifiHeader_MatchesCaptureFormats()
    {
        await SeedDeviceAsync(HeaderMac, authKey: null);
        var lines = await RecomputeAndParseAsync(HeaderMac);

        Assert.Equal("10.6.106", lines["unifi.version"]);
        Assert.Equal(OpenInformServerFactory.ControllerUuid, lines["unifi.anonymous_controller_id"]);
        Assert.Equal(lines["unifi.anonymous_controller_id"], lines["unifi.reporterid"]);
        Assert.True(Guid.TryParse(lines["unifi.anonymous_site_id"], out _),
            $"anonymous_site_id is not a uuid: {lines["unifi.anonymous_site_id"]}");
        Assert.True(IsHex(lines["unifi.siteid"], 24),
            $"siteid is not 24 hex chars: {lines["unifi.siteid"]}");
    }

    [Fact]
    public async Task IdentityKey_StableAcrossProvisionCycles_AndNotPlaceholder()
    {
        await SeedDeviceAsync(NoKeyMac, authKey: null);

        // Two recompute cycles in separate scopes: the key is minted once,
        // persisted, and reused; it is never the empty placeholder.
        var first = await RecomputeAndParseAsync(NoKeyMac);
        var second = await RecomputeAndParseAsync(NoKeyMac);

        Assert.True(IsHex(first["unifi.key"], 32), $"unifi.key is not 32 hex chars: '{first["unifi.key"]}'");
        Assert.Equal(first["unifi.key"], second["unifi.key"]);
        Assert.Equal(first["unifi.key"], first["switch.wevent.key"]);
    }

    [Fact]
    public async Task DeviceWithAuthKey_PushesOwnKeyAsUnifiKey()
    {
        await SeedDeviceAsync(OwnKeyMac, OwnAuthKey);
        var lines = await RecomputeAndParseAsync(OwnKeyMac);
        Assert.Equal(OwnAuthKey, lines["unifi.key"]);
        Assert.Equal(OwnAuthKey, lines["switch.wevent.key"]);
    }
}
