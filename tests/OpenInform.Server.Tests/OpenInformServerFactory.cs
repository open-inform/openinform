using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace OpenInform.Server.Tests;

/// <summary>
/// Boots the real server against a throwaway Sqlite file, with a fixed
/// controller identity and the UDP discovery responder disabled (tests never
/// open sockets).
/// </summary>
public class OpenInformServerFactory : WebApplicationFactory<Program>
{
    public const string ControllerUuid = "63babe92-771a-e16e-8bfa-6675c7faf46d";
    public const string InformUrl = "http://controller.test:8080/inform";
    public const string StunUrl = "stun://controller.test:3478";
    public const string AdminApiKey = "test-only-admin-key";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"openinform-server-tests-{Guid.NewGuid():N}.db");

    public OpenInformServerFactory()
    {
        // AddOpenInformData reads the connection string from builder.Configuration
        // while Program.cs is registering services, before WebApplicationFactory
        // applies ConfigureAppConfiguration sources. Only environment variables
        // are visible that early; test parallelization is disabled assembly-wide
        // so per-class values cannot race.
        Environment.SetEnvironmentVariable("Database__Provider", "Sqlite");
        Environment.SetEnvironmentVariable("Database__ConnectionString", $"Data Source={_dbPath}");
    }

    public new HttpClient CreateClient()
    {
        var client = base.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminApiKey);
        return client;
    }

    public HttpClient CreateUnauthenticatedClient() => base.CreateClient();

    /// <summary>Discovery is off by default so tests never open UDP sockets.</summary>
    protected virtual bool DiscoveryEnabled => false;

    protected virtual int DiscoveryPort => 10001;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Admin:ApiKey"] = AdminApiKey,
                ["OpenInform:ControllerUuid"] = ControllerUuid,
                ["OpenInform:InformUrl"] = InformUrl,
                ["OpenInform:StunUrl"] = StunUrl,
                ["OpenInform:Discovery:Enabled"] = DiscoveryEnabled ? "true" : "false",
                ["OpenInform:Discovery:Port"] = DiscoveryPort.ToString(),
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            try
            {
                File.Delete(_dbPath);
            }
            catch (IOException)
            {
                // Temp DB still held open; the OS temp cleaner will get it.
            }
        }
    }
}
