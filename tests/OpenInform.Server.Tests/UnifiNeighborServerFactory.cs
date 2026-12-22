using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenInform.Unifi;

namespace OpenInform.Server.Tests;

/// <summary>In-memory IUnifiNeighborDb substitute; tests seed it directly.</summary>
public sealed class FakeUnifiNeighborDb : IUnifiNeighborDb
{
    public List<UnifiNeighborDevice> Devices { get; } = new();

    public Task<IReadOnlyList<UnifiNeighborDevice>> ListDevicesAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<UnifiNeighborDevice>>(Devices);

    public Task<UnifiNeighborDevice?> FindByMacAsync(string mac, CancellationToken ct = default)
        => Task.FromResult(Devices.FirstOrDefault(d => d.Mac.Equals(mac, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Records devmgr calls; ThrowOnCall simulates a UniFi-side failure.</summary>
public sealed class FakeUnifiControllerApi : IUnifiControllerApi
{
    public List<(string Site, string Mac, string InformUrl)> Calls { get; } = new();
    public Exception? ThrowOnCall { get; set; }

    public Task RepointDeviceAsync(string site, string mac, string informUrl, CancellationToken ct)
    {
        if (ThrowOnCall is not null)
            throw ThrowOnCall;
        Calls.Add((site, mac, informUrl));
        return Task.CompletedTask;
    }

    public Task CancelDeviceMigrationAsync(string site, string mac, CancellationToken ct)
    {
        if (ThrowOnCall is not null)
            throw ThrowOnCall;
        return Task.CompletedTask;
    }
}

/// <summary>Server booted with the UniFi neighbor integration enabled and its Mongo store faked.</summary>
public class UnifiNeighborServerFactory : OpenInformServerFactory
{
    public FakeUnifiNeighborDb Neighbor { get; } = new();
    public FakeUnifiControllerApi ControllerApi { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["UnifiNeighbor:Enabled"] = "true",
                ["UnifiNeighbor:AdminUser"] = "admin",
                ["UnifiNeighbor:AdminPassword"] = "secret",
            });
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IUnifiNeighborDb>();
            services.AddSingleton<IUnifiNeighborDb>(Neighbor);
            services.RemoveAll<IUnifiControllerApi>();
            services.AddSingleton<IUnifiControllerApi>(ControllerApi);
        });
    }
}
