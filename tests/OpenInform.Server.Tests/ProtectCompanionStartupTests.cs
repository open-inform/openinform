using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenInform.Server.Services;
using OpenInform.Unifi.Protect;

namespace OpenInform.Server.Tests;

public class ProtectCompanionStartupTests
{
    [Fact]
    public async Task DefaultConfiguration_StartsWithoutContactingProtect()
    {
        using var factory = new OpenInformServerFactory();
        using var client = factory.CreateClient();

        var health = await client.GetAsync("/healthz/db");
        var inventory = await client.GetAsync("/api/protect-companion/inventory");

        health.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, inventory.StatusCode);
        using var json = JsonDocument.Parse(await inventory.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Inventory_RequiresViewerAuthorization()
    {
        using var factory = new OpenInformServerFactory();
        using var client = factory.CreateUnauthenticatedClient();

        var response = await client.GetAsync("/api/protect-companion/inventory");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void EnabledConfiguration_FailsClosedWithoutRequiredSettings()
    {
        using var factory = new IncompleteEnabledProtectFactory();

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("Protect companion", exception.Message);
    }

    [Fact]
    public async Task EnabledConfiguration_ReturnsReadOnlyInventory()
    {
        using var factory = new EnabledProtectFactory();
        using var client = factory.CreateClient();
        var poller = factory.Services.GetServices<IHostedService>().OfType<ProtectCompanionPoller>().Single();
        await poller.RefreshAsync();

        var response = await client.GetAsync("/api/protect-companion/inventory");

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("enabled").GetBoolean());
        Assert.False(json.RootElement.GetProperty("stale").GetBoolean());
        Assert.Equal("7.4.119", json.RootElement.GetProperty("snapshot").GetProperty("applicationVersion").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("snapshot").GetProperty("objects").GetArrayLength());
    }

    private sealed class IncompleteEnabledProtectFactory : OpenInformServerFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ProtectCompanion:Enabled"] = "true",
                });
            });
        }
    }

    private sealed class EnabledProtectFactory : OpenInformServerFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ProtectCompanion:Enabled"] = "true",
                    ["ProtectCompanion:ConsoleBaseUrl"] =
                        "https://protect-console.example.test/proxy/protect/integration",
                    ["ProtectCompanion:ApiKey"] = "test-only-protect-key",
                });
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IProtectInventorySource>();
                services.AddSingleton<IProtectInventorySource>(new StubSource());
            });
        }
    }

    private sealed class StubSource : IProtectInventorySource
    {
        public Task<ProtectInventorySnapshot> ReadSnapshotAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProtectInventorySnapshot(
                "https://protect-console.example.test/proxy/protect/integration",
                new DateTimeOffset(2026, 12, 20, 1, 2, 3, TimeSpan.Zero),
                IsSimulated: false,
                new[]
                {
                    new ProtectInventoryObject(
                        "bridge-example-001",
                        ProtectInventoryObjectKind.Gateway,
                        "Example gateway",
                        "USL-Gateway",
                        null,
                        "CONNECTED"),
                },
                "7.4.119"));
    }
}
