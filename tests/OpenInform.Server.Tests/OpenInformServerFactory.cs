using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Services;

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
    private readonly string _testStateDirectory = Path.Combine(Path.GetTempPath(), $"openinform-server-tests-{Guid.NewGuid():N}");

    public OpenInformServerFactory()
    {
        Directory.CreateDirectory(_testStateDirectory);
        // AddOpenInformData reads the connection string from builder.Configuration
        // while Program.cs is registering services, before WebApplicationFactory
        // applies ConfigureAppConfiguration sources. Only environment variables
        // are visible that early; test parallelization is disabled assembly-wide
        // so per-class values cannot race.
        Environment.SetEnvironmentVariable("Database__Provider", "Sqlite");
        Environment.SetEnvironmentVariable("Database__ConnectionString", $"Data Source={_dbPath}");
        Environment.SetEnvironmentVariable("Ssh__MasterKeyPath", Path.Combine(_testStateDirectory, "ssh-master.key"));
    }

    public new HttpClient CreateClient()
    {
        var client = base.CreateClient();
        EnsureUplinkBox();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminApiKey);
        return client;
    }

    public HttpClient CreateUnauthenticatedClient()
    {
        var client = base.CreateClient();
        EnsureUplinkBox();
        return client;
    }

    /// <summary>Discovery is off by default so tests never open UDP sockets.</summary>
    protected virtual bool DiscoveryEnabled => false;

    protected virtual int DiscoveryPort => 10001;

    internal void EnsureUplinkBox()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        if (db.UplinkBoxes.Any(b => b.Id == UplinkTestData.BoxId))
            return;
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        db.UplinkBoxes.Add(new UplinkBox
        {
            Id = UplinkTestData.BoxId,
            Name = "Test box",
            EventUrl = UplinkTestData.EventUrl,
            CreatedAt = DateTime.UtcNow,
        });
        db.UplinkBoxKeys.Add(new UplinkBoxKey
        {
            BoxId = UplinkTestData.BoxId,
            KeyId = UplinkTestData.KeyId,
            ProtectedSecret = protector.Protect(UplinkTestData.Secret),
            State = UplinkBoxService.Active,
            CreatedAt = DateTime.UtcNow,
        });
        db.SaveChanges();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Admin:ApiKey"] = AdminApiKey,
                ["Ssh:MasterKeyPath"] = Path.Combine(_testStateDirectory, "ssh-master.key"),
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
            Environment.SetEnvironmentVariable("Ssh__MasterKeyPath", null);
            try
            {
                File.Delete(_dbPath);
            }
            catch (IOException)
            {
                // Temp DB still held open; the OS temp cleaner will get it.
            }
            try
            {
                Directory.Delete(_testStateDirectory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException)
            {
                // The OS temp cleaner will get files still held by a test host.
            }
        }
    }
}
