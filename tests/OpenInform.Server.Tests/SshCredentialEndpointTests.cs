using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Endpoints;
using OpenInform.Server.Security;
using OpenInform.Server.Services.SshCredentials;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Tests;

public sealed class SshCredentialEndpointTests
{
    private const string Mac = "aa:bb:cc:dd:ee:ff";
    private const string Password = "test-only-one-shot-password";

    [Fact]
    public async Task ObservationAndReadRequireOperator()
    {
        await using var api = await CredentialApi.StartAsync();
        await api.SeedDeviceAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, await GetStatus(api.Client(), "/observe", post: true));
        Assert.Equal(HttpStatusCode.Forbidden, await GetStatus(api.Client("Viewer"), "/observe", post: true));
        Assert.Equal(HttpStatusCode.NotFound, await GetStatus(api.Client("Operator"), ""));

        var response = await api.Client("Operator").PostAsync(BasePath(Mac) + "/observe", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ssh-ed25519", json.RootElement.GetProperty("algorithm").GetString());
        Assert.Equal(api.Bootstrap.Fingerprint.Value, json.RootElement.GetProperty("fingerprint").GetString());
        Assert.Equal("192.0.2.20", api.Bootstrap.LastObservedHost);
        Assert.Equal(22, api.Bootstrap.LastObservedPort);
    }

    [Fact]
    public async Task CreationAndRevocationRequireSecurityAdminStepUp()
    {
        await using var api = await CredentialApi.StartAsync();
        await api.SeedDeviceAsync();
        var request = CreateRequest(api);

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client().PostAsJsonAsync(BasePath(Mac), request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Client("Operator", stepUp: true).PostAsJsonAsync(BasePath(Mac), request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Client("SecurityAdmin").PostAsJsonAsync(BasePath(Mac), request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Client("SecurityAdmin", stepUp: true).DeleteAsync(BasePath(Mac))).StatusCode);
        Assert.Null(api.Bootstrap.LastRequest);
        Assert.Null(api.Bootstrap.LastCommand);
    }

    [Fact]
    public async Task LifecycleUsesFixedDeviceAndNeverDisclosesPrivateMaterial()
    {
        await using var api = await CredentialApi.StartAsync();
        var deviceId = await api.SeedDeviceAsync();
        var client = api.Client("SecurityAdmin", stepUp: true);

        var createResponse = await client.PostAsJsonAsync(BasePath(Mac), CreateRequest(api));
        var createBody = await createResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
        Assert.DoesNotContain(Password, createBody, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", createBody, StringComparison.Ordinal);
        Assert.Equal("192.0.2.20", api.Bootstrap.LastRequest!.Host);
        Assert.Equal(22, api.Bootstrap.LastRequest.Port);
        Assert.Equal(Password, api.Bootstrap.LastRequest.Password);
        using (var created = JsonDocument.Parse(createBody))
        {
            var publicKey = created.RootElement.GetProperty("publicKey").GetString();
            Assert.StartsWith("ssh-ed25519 ", publicKey, StringComparison.Ordinal);
            var keyParts = publicKey!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains($"{keyParts[0]} {keyParts[1]}", api.Bootstrap.LastCommand, StringComparison.Ordinal);
            Assert.True(created.RootElement.GetProperty("active").GetBoolean());
        }

        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var stored = await db.DeviceSshCredentials.SingleAsync(item => item.DeviceId == deviceId);
            Assert.StartsWith("v1.", stored.ProtectedPrivateKey, StringComparison.Ordinal);
            Assert.DoesNotContain("PRIVATE KEY", stored.ProtectedPrivateKey, StringComparison.Ordinal);
        }

        var readResponse = await api.Client("Operator").GetAsync(BasePath(Mac));
        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        Assert.DoesNotContain("PRIVATE KEY", await readResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var revokeResponse = await client.DeleteAsync(BasePath(Mac));
        Assert.Equal(HttpStatusCode.OK, revokeResponse.StatusCode);
        using var revoked = JsonDocument.Parse(await revokeResponse.Content.ReadAsStringAsync());
        Assert.False(revoked.RootElement.GetProperty("active").GetBoolean());
        Assert.NotEqual("null", revoked.RootElement.GetProperty("revokedAt").ToString());
    }

    [Fact]
    public async Task FailedInstallationDoesNotPersistOrEchoSecrets()
    {
        await using var api = await CredentialApi.StartAsync();
        await api.SeedDeviceAsync();
        api.Bootstrap.NextResult = new SshCommandResult(7, "", "private-device-output-must-not-leak");

        var response = await api.Client("SecurityAdmin", stepUp: true)
            .PostAsJsonAsync(BasePath(Mac), CreateRequest(api));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.DoesNotContain(Password, body, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", body, StringComparison.Ordinal);
        Assert.DoesNotContain("private-device-output-must-not-leak", body, StringComparison.Ordinal);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        Assert.False(await db.DeviceSshCredentials.AnyAsync());
    }

    private static CreateSshCredentialRequest CreateRequest(CredentialApi api) => new(
        "admin",
        "ssh-ed25519",
        api.Bootstrap.Fingerprint.Value,
        Password);

    private static string BasePath(string mac) => $"/api/devices/{mac}/ssh/credentials";

    private static async Task<HttpStatusCode> GetStatus(HttpClient client, string suffix, bool post = false)
    {
        var response = post
            ? await client.PostAsync(BasePath(Mac) + suffix, null)
            : await client.GetAsync(BasePath(Mac) + suffix);
        return response.StatusCode;
    }

    private sealed class CredentialApi : IAsyncDisposable
    {
        private readonly TemporarySecretProtector _secrets = new();
        private WebApplication? _app;

        public FakeBootstrapClient Bootstrap { get; } = new();

        public IServiceProvider Services => _app!.Services;

        public static async Task<CredentialApi> StartAsync()
        {
            var api = new CredentialApi();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            var databasePath = Path.Combine(api._secrets.DirectoryPath, "credentials.db");
            builder.Services.AddDbContext<OpenInformDbContext>(options => options.UseSqlite($"Data Source={databasePath}"));
            builder.Services.AddSingleton<ISecretProtector>(api._secrets.Protector);
            builder.Services.AddSingleton<ISshBootstrapClient>(api.Bootstrap);
            builder.Services.AddScoped<SshCredentialService>();
            builder.Services.AddAuthentication("CredentialTest")
                .AddScheme<AuthenticationSchemeOptions, CredentialTestAuthenticationHandler>("CredentialTest", null);
            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy(SshCredentialEndpoints.OperatorPolicy, policy =>
                    policy.RequireAuthenticatedUser().RequireRole("Operator", "SecurityAdmin"));
                options.AddPolicy(SshCredentialEndpoints.SecurityAdminStepUpPolicy, policy =>
                    policy.RequireAuthenticatedUser().RequireRole("SecurityAdmin").RequireClaim("step_up", "true"));
            });
            api._app = builder.Build();
            api._app.UseAuthentication();
            api._app.UseAuthorization();
            api._app.MapSshCredentialEndpoints();
            await api._app.StartAsync();
            return api;
        }

        public HttpClient Client(string? role = null, bool stepUp = false)
        {
            var client = _app!.GetTestClient();
            if (role is not null)
            {
                client.DefaultRequestHeaders.Add("X-Credential-Test-Role", role);
            }

            if (stepUp)
            {
                client.DefaultRequestHeaders.Add("X-Credential-Test-Step-Up", "true");
            }

            return client;
        }

        public async Task<int> SeedDeviceAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            await db.Database.EnsureCreatedAsync();
            var site = new Site { Name = "Credential endpoint test" };
            db.Sites.Add(site);
            await db.SaveChangesAsync();
            var device = new Device
            {
                SiteId = site.Id,
                MAC = "AABBCCDDEEFF",
                IpAddress = "192.0.2.20",
            };
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            return device.Id;
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }

            _secrets.Dispose();
        }
    }

    private sealed class FakeBootstrapClient : ISshBootstrapClient
    {
        public SshHostKeyFingerprint Fingerprint { get; } =
            SshHostKeyFingerprint.FromPublicKey("test-host-key"u8.ToArray());

        public SshBootstrapRequest? LastRequest { get; private set; }

        public string? LastCommand { get; private set; }

        public string? LastObservedHost { get; private set; }

        public int LastObservedPort { get; private set; }

        public SshCommandResult NextResult { get; set; } = new(0, "", "");

        public Task<SshHostKeyObservation> ObserveHostKeyAsync(
            string host,
            int port,
            CancellationToken cancellationToken = default)
        {
            LastObservedHost = host;
            LastObservedPort = port;
            return Task.FromResult(new SshHostKeyObservation("ssh-ed25519", Fingerprint));
        }

        public Task<SshCommandResult> ExecuteAsync(
            SshBootstrapRequest request,
            string command,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            LastCommand = command;
            return Task.FromResult(NextResult);
        }
    }

    private sealed class CredentialTestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Credential-Test-Role"].ToString();
            if (string.IsNullOrEmpty(role))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.Name, "credential-test-user"),
                new(ClaimTypes.Role, role),
            };
            if (Request.Headers["X-Credential-Test-Step-Up"] == "true")
            {
                claims.Add(new Claim("step_up", "true"));
            }

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
