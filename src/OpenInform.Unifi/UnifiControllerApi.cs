using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenInform.Unifi;

/// <summary>
/// IUnifiControllerApi against the reference controller's session API
/// (POST /api/login, cookie session, then devmgr commands). The
/// controller's certificate is self-signed by design (loopback or trusted
/// segment), so validation is bypassed. Proven live against 10.6.106:
/// devmgr "migrate" sets migrate_inform_url on the device document and
/// queues the mgmt_cfg setparam that repoints the device
/// (docs/neighbor-migration.md).
/// </summary>
public sealed class UnifiControllerApi : IUnifiControllerApi
{
    private readonly HttpClient http;
    private readonly string? user;
    private readonly string? password;

    public UnifiControllerApi(HttpClient http, string? user, string? password)
    {
        this.http = http;
        this.user = user;
        this.password = password;
    }

    public static UnifiControllerApi Create(string baseUrl, string? user, string? password)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback =
                HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        return new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri(baseUrl) }, user, password);
    }

    public async Task RepointDeviceAsync(string site, string mac, string informUrl, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
            throw new InvalidOperationException(
                "UniFi admin credentials are not configured (UnifiNeighbor:AdminUser/AdminPassword)");

        await PostCheckedAsync("/api/login", new { username = user, password }, ct);
        await PostCheckedAsync($"/api/s/{site}/cmd/devmgr",
            new { cmd = "migrate", mac, inform_url = informUrl }, ct);
    }

    private async Task PostCheckedAsync(string path, object payload, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(path, payload, ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var rc = doc.RootElement.TryGetProperty("meta", out var meta)
            ? meta.GetProperty("rc").GetString()
            : null;
        if (rc != "ok")
            throw new InvalidOperationException($"UniFi API {path} returned rc={rc ?? "<none>"}");
    }
}
