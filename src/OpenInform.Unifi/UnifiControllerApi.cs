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
        await LoginAsync(ct);
        await PostCheckedAsync($"/api/s/{site}/cmd/devmgr",
            new { cmd = "migrate", mac, inform_url = informUrl }, ct);
    }

    public async Task CancelDeviceMigrationAsync(string site, string mac, CancellationToken ct)
    {
        await LoginAsync(ct);
        await PostCheckedAsync($"/api/s/{site}/cmd/devmgr",
            new { cmd = "cancel-migrate", mac }, ct);
    }

    public async Task<UnifiNeighborDevice?> GetDeviceAsync(string site, string mac, CancellationToken ct)
    {
        await LoginAsync(ct);
        using var response = await http.GetAsync($"/api/s/{site}/stat/device", ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        CheckResponse(doc.RootElement, $"/api/s/{site}/stat/device");
        foreach (var item in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            if (!StringEquals(item, "mac", mac))
                continue;
            return new UnifiNeighborDevice(
                GetString(item, "mac") ?? mac,
                GetString(item, "name"),
                GetString(item, "model"),
                GetString(item, "model_display"),
                GetString(item, "ip"),
                GetString(item, "version"),
                item.TryGetProperty("adopted", out var adopted) && adopted.GetBoolean(),
                item.TryGetProperty("last_seen", out var seen) && seen.TryGetInt64(out var unix)
                    ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime
                    : null,
                GetString(item, "inform_url"),
                GetString(item, "cfgversion"),
                AuthkeyHex: null,
                InformIp: GetString(item, "inform_ip"),
                State: item.TryGetProperty("state", out var state) && state.TryGetInt32(out var stateId)
                    ? stateId
                    : null,
                MigrateInformUrl: GetString(item, "migrate_inform_url"));
        }
        return null;
    }

    public async Task<string> GetExpectedSystemCfgAsync(string site, string mac, CancellationToken ct)
    {
        await LoginAsync(ct);
        using var response = await http.GetAsync($"/diag/s/{site}/device/{mac}", ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty("expected_system_cfg", out var config))
            throw new InvalidOperationException("UniFi diagnostics did not include expected_system_cfg");
        if (config.ValueKind == JsonValueKind.String)
            return config.GetString() ?? "";
        if (config.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("UniFi expected_system_cfg has an unsupported format");
        var lines = config.EnumerateArray().Select(line => line.GetString()
            ?? throw new InvalidOperationException("UniFi expected_system_cfg contains a non-string line"));
        return string.Join('\n', lines) + "\n";
    }

    private Task LoginAsync(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
            throw new InvalidOperationException(
                "UniFi admin credentials are not configured (UnifiNeighbor:AdminUser/AdminPassword)");
        return PostCheckedAsync("/api/login", new { username = user, password }, ct);
    }

    private static bool StringEquals(JsonElement item, string key, string value) =>
        item.TryGetProperty(key, out var property) &&
        string.Equals(property.GetString(), value, StringComparison.OrdinalIgnoreCase);

    private static string? GetString(JsonElement item, string key) =>
        item.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private async Task PostCheckedAsync(string path, object payload, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(path, payload, ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        CheckResponse(doc.RootElement, path);
    }

    private static void CheckResponse(JsonElement root, string path)
    {
        var rc = root.TryGetProperty("meta", out var meta)
            ? meta.GetProperty("rc").GetString()
            : null;
        if (rc != "ok")
            throw new InvalidOperationException($"UniFi API {path} returned rc={rc ?? "<none>"}");
    }
}
