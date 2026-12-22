using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;
using OpenInform.Server.Endpoints;
using OpenInform.Server.Security;
using OpenInform.Server.Services.Identity;

namespace OpenInform.Server.Tests;

internal sealed class IdentityTestHost : IAsyncDisposable
{
    public const string LegacyKey = "test-legacy-admin-key";
    public const string StrongPassword = "correct-horse-battery-staple";
    private readonly SqliteConnection _connection;
    private readonly IHost _host;

    public IdentityTestHost(bool configureLegacyKey = true, bool allowInsecureCookies = false)
    {
        Time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        var builder = new HostBuilder().ConfigureWebHost(webBuilder => webBuilder
            .UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddRouting();
                services.Configure<AdminOptions>(options =>
                {
                    options.ApiKey = configureLegacyKey ? LegacyKey : null;
                    options.AllowInsecureCookies = allowInsecureCookies;
                });
                services.AddDbContext<OpenInformDbContext>(options => options.UseSqlite(_connection));
                services.AddSingleton<ISecretProtector, TestSecretProtector>();
                services.AddSingleton<TimeProvider>(Time);
                services.AddControllerIdentity();
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseControllerIdentity();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.MapIdentityEndpoints();
                    endpoints.MapPortProfileEndpoints();
                    endpoints.MapGet("/api/probe/read", () => Results.Ok())
                        .RequireAuthorization(ControllerIdentityPolicies.Viewer);
                    endpoints.MapPost("/api/probe/write", () => Results.Ok())
                        .RequireAuthorization(ControllerIdentityPolicies.Operator);
                    endpoints.MapGet("/api/probe/ssh", () => Results.Ok())
                        .RequireAuthorization(ControllerIdentityPolicies.SecurityAdminStepUp);
                    endpoints.MapGet("/status", () => Results.Ok(new { server_running = true }));
                });
            }));
        _host = builder.Start();
        Client = _host.GetTestClient();
        Client.BaseAddress = new Uri("https://localhost");
        using var scope = _host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<OpenInformDbContext>().Database.EnsureCreated();
    }

    public ManualTimeProvider Time { get; }
    public HttpClient Client { get; private set; }

    public void UseHttpBaseAddress()
    {
        Client.Dispose();
        Client = _host.GetTestClient();
        Client.BaseAddress = new Uri("http://localhost");
    }

    public void ClearCookie() => Cookie = null;
    public string? Cookie { get; private set; }
    public string? LastSetCookie { get; private set; }

    public async Task<HttpResponseMessage> RequestAsync(
        HttpMethod method,
        string path,
        object? body = null,
        bool includeCookie = true,
        string? legacyKey = null,
        string? origin = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        if (includeCookie && Cookie is not null)
            request.Headers.Add("Cookie", Cookie);
        if (legacyKey is not null)
            request.Headers.Add("X-Api-Key", legacyKey);
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        var response = await Client.SendAsync(request);
        CaptureCookie(response);
        return response;
    }

    public async Task<int> BootstrapAsync(string username = "Admin")
    {
        using var response = await RequestAsync(HttpMethod.Post, "/api/auth/users",
            new { username, password = StrongPassword, role = "SecurityAdmin" }, false, LegacyKey);
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetInt32();
    }

    public async Task<string> LoginAndCaptureSessionAsync(string username = "admin", string password = StrongPassword)
    {
        using var response = await RequestAsync(HttpMethod.Post, "/api/auth/login",
            new { username, password }, false);
        response.EnsureSuccessStatusCode();
        Assert.NotNull(LastSetCookie);
        return LastSetCookie;
    }

    public async Task LoginAsync(string username = "admin", string password = StrongPassword)
    {
        using var response = await RequestAsync(HttpMethod.Post, "/api/auth/login",
            new { username, password }, false);
        response.EnsureSuccessStatusCode();
        Assert.NotNull(Cookie);
    }

    public async Task<string> EnrollAndConfirmTotpAsync()
    {
        using var enrollment = await RequestAsync(HttpMethod.Post, "/api/auth/totp/enrollment");
        enrollment.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await enrollment.Content.ReadAsStreamAsync());
        var secret = json.RootElement.GetProperty("secret").GetString()!;
        var code = CurrentCode(secret);
        using var confirmation = await RequestAsync(HttpMethod.Post, "/api/auth/totp/confirmation",
            new { code });
        confirmation.EnsureSuccessStatusCode();
        return secret;
    }

    public string CurrentCode(string secret)
    {
        var step = Time.GetUtcNow().ToUnixTimeSeconds() / 30;
        return ControllerTotpService.ComputeCodeForTest(secret, step);
    }

    public void UseSession(string? cookie) => Cookie = cookie;

    public async Task SeedAsync(Action<OpenInformDbContext> seed)
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        seed(db);
        await db.SaveChangesAsync();
    }

    public async Task<ControllerUserSnapshot> UserAsync(int id)
    {
        using var scope = _host.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<OpenInformDbContext>()
            .ControllerUsers.AsNoTracking().SingleAsync(u => u.Id == id);
        return new ControllerUserSnapshot(user.Username, user.PasswordHash, user.Role,
            user.ProtectedTotpSecret, user.TotpEnabled, user.LastUsedTotpStep, user.DisabledAt);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        _host.Dispose();
        await _connection.DisposeAsync();
    }

    private void CaptureCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
            return;
        var cookie = values.SingleOrDefault(v =>
            v.StartsWith(ControllerIdentityDefaults.CookieName + "=", StringComparison.Ordinal));
        if (cookie is null)
            return;
        LastSetCookie = cookie;
        var pair = cookie.Split(';')[0];
        Cookie = pair == ControllerIdentityDefaults.CookieName + "=" ? null : pair;
    }
}

internal sealed record ControllerUserSnapshot(
    string Username,
    string PasswordHash,
    string Role,
    string? ProtectedTotpSecret,
    bool TotpEnabled,
    long? LastUsedTotpStep,
    DateTime? DisabledAt);

internal sealed class TestSecretProtector : ISecretProtector
{
    private const string Prefix = "test-protected:";

    public string Protect(string plaintext) =>
        Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

    public string Unprotect(string protectedText)
    {
        if (!protectedText.StartsWith(Prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid protected test value");
        return Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[Prefix.Length..]));
    }
}

internal sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan duration) => _now += duration;
}
