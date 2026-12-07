using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenInform.Core.Inform;

// Drives a synthetic UniFi device through the full lifecycle against a live
// OpenInform controller (docs/protocol/05-adoption.md, 06-config-push.md):
// default-key inform -> 404/pending -> adopt -> mgmt_cfg setparam -> re-inform
// with the minted authkey (GCM, as mgmt_cfg requests) -> initial provision
// push -> ack -> forced re-provision -> ack. Used for the phase-5 first
// deployment test when no real device is on the LAN.
//
// Usage: dotnet run -- <baseUrl> [captureDir]
//   Set OPENINFORM_ADMIN_KEY to the server's Admin:ApiKey.
//   captureDir, when given, receives the decrypted JSON of the first inform
//   request and of every setparam/noop response, for fixture capture.

var baseUrl = args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:8080";
var captureDir = args.Length > 1 ? args[1] : null;
if (captureDir is not null)
    Directory.CreateDirectory(captureDir);

const string macHex = "245a4cdead01";
const string macColon = "24:5a:4c:de:ad:01";

var failures = 0;
void Check(bool ok, string label, string detail)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {label,-46} {detail}");
    if (!ok) failures++;
}

using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
var adminApiKey = Environment.GetEnvironmentVariable("OPENINFORM_ADMIN_KEY");
if (!string.IsNullOrWhiteSpace(adminApiKey))
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminApiKey);

static string InformJson(string cfgVersion, string version = "6.5.59.14777", string? notifPayload = null)
{
    var notif = notifPayload is null
        ? ""
        : $""","inform_as_notif":true,"notif_reason":"event","notif_payload":{notifPayload}""";
    return $$"""
        {"cfgversion":"{{cfgVersion}}","model":"USL8A","model_display":"USW-Aggregation","version":"{{version}}","ip":"192.0.2.199","mac":"24:5a:4c:de:ad:01","netmask":"255.255.254.0","inform_url":"http://192.0.2.1:8080/inform","state":1,"uptime":1234,"hostname":"DeviceSim-Aggregation"{{notif}}}
        """;
}

static byte[] BuildInform(string json, string authKey, bool gcm)
{
    var key = InformCrypto.ParseAuthKey(authKey);
    var envelope = new InformEnvelope
    {
        HwAddr = Convert.FromHexString(macHex),
        Iv = RandomNumberGenerator.GetBytes(InformEnvelope.IvLength),
        Flags = gcm ? InformFlags.Encrypted | InformFlags.AesGcm : InformFlags.Encrypted,
    };
    var plaintext = Encoding.UTF8.GetBytes(json);
    if (envelope.IsGcm)
    {
        // datalen must cover ciphertext + tag before the header is used as AAD.
        envelope.Payload = new byte[plaintext.Length + InformCrypto.GcmTagLength];
        envelope.Payload = InformCrypto.EncryptGcm(key, envelope.Iv, envelope.SerializeHeader(), plaintext);
    }
    else
    {
        envelope.Payload = InformCrypto.EncryptCbc(key, envelope.Iv, plaintext);
    }
    return envelope.Serialize();
}

async Task<(HttpStatusCode Status, JsonDocument? Json)> InformAsync(
    string cfgVersion, string authKey, bool gcm, string? captureName,
    string version = "6.5.59.14777", string? notifPayload = null)
{
    var content = new ByteArrayContent(BuildInform(InformJson(cfgVersion, version, notifPayload), authKey, gcm));
    content.Headers.ContentType = new MediaTypeHeaderValue("application/x-binary");
    var response = await client.PostAsync("/inform", content);
    if (response.StatusCode != HttpStatusCode.OK)
        return (response.StatusCode, null);

    var bytes = await response.Content.ReadAsByteArrayAsync();
    var envelope = InformEnvelope.Parse(bytes);
    var plaintext = InformCrypto.DecryptPayload(envelope, InformCrypto.ParseAuthKey(authKey));
    if (captureName is not null && captureDir is not null)
        await File.WriteAllBytesAsync(Path.Combine(captureDir, captureName), plaintext);
    return (response.StatusCode, JsonDocument.Parse(plaintext));
}

static Dictionary<string, string> ParseMgmtCfg(string mgmtCfg) =>
    mgmtCfg
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => line.TrimEnd('\r').Split('=', 2))
        .ToDictionary(parts => parts[0], parts => parts.Length > 1 ? parts[1] : "");

async Task<JsonDocument> GetDeviceAsync() =>
    JsonDocument.Parse(await client.GetStringAsync($"/api/devices/{macColon}"));

Console.WriteLine($"DeviceSim: synthetic USW-Aggregation {macColon} against {baseUrl}");
var cfgVersion = "1111111111111111";

// 1. Factory device informs with the default key: unknown -> 404 (pending).
if (captureDir is not null)
    await File.WriteAllTextAsync(Path.Combine(captureDir, "inform-request.json"), InformJson(cfgVersion));
var (firstStatus, _) = await InformAsync(cfgVersion, InformCrypto.DefaultAuthKey, gcm: false, captureName: null);
Check(firstStatus == HttpStatusCode.NotFound, "1 inform(default key) rejected", $"HTTP {(int)firstStatus} (expect 404)");

// 2. The inform created a pending device record.
using (var device = await GetDeviceAsync())
{
    var state = device.RootElement.GetProperty("state").GetString();
    Check(state == "Pending", "2 device record is Pending", $"state={state}");
}

// 3. Admin clicks Adopt.
var adopt = await client.PostAsync($"/api/devices/{macColon}/adopt", content: null);
Check(adopt.StatusCode == HttpStatusCode.Accepted, "3 POST adopt", $"HTTP {(int)adopt.StatusCode} (expect 202)");

// 4. Next default-key inform gets the adoption setparam with mgmt_cfg.
var (adoptStatus, adoptResp) = await InformAsync(cfgVersion, InformCrypto.DefaultAuthKey, gcm: false, captureName: "setparam-adoption.json");
Check(adoptStatus == HttpStatusCode.OK && adoptResp is not null, "4 inform(default key) accepted", $"HTTP {(int)adoptStatus} (expect 200)");
string authKey;
string adoptCfgVersion;
using (adoptResp)
{
    var type = adoptResp!.RootElement.GetProperty("_type").GetString();
    Check(type == "setparam", "4 adoption response is setparam", $"_type={type}");
    var mgmtCfg = ParseMgmtCfg(adoptResp.RootElement.GetProperty("mgmt_cfg").GetString()!);
    authKey = mgmtCfg["authkey"];
    adoptCfgVersion = mgmtCfg["cfgversion"];
    Check(authKey != InformCrypto.DefaultAuthKey && authKey.Length == 32, "4 mgmt_cfg mints new authkey", "authkey=<redacted>");
    Check(mgmtCfg.TryGetValue("inform_url", out var informUrl), "4 mgmt_cfg sets inform_url", $"inform_url={informUrl}");
}

// 5. Device re-informs with the new authkey (GCM, per use_aes_gcm=true):
// adoption completes and the queued initial provision push rides along.
var (managedStatus, managedResp) = await InformAsync(adoptCfgVersion, authKey, gcm: true, captureName: "setparam-initial-provision.json");
Check(managedStatus == HttpStatusCode.OK && managedResp is not null, "5 inform(new authkey, GCM)", $"HTTP {(int)managedStatus} (expect 200)");
string pushCfgVersion;
using (managedResp)
{
    var type = managedResp!.RootElement.GetProperty("_type").GetString();
    Check(type == "setparam", "5 initial provision push is setparam", $"_type={type}");
    Check(managedResp.RootElement.TryGetProperty("system_cfg", out _), "5 push carries system_cfg", "system_cfg present");
    pushCfgVersion = managedResp.RootElement.GetProperty("cfgversion").GetString()!;
}

// 6. Device record shows Adopted.
using (var device = await GetDeviceAsync())
{
    var state = device.RootElement.GetProperty("state").GetString();
    Check(state == "Adopted", "6 device record is Adopted", $"state={state}");
}

// 7. Device informs back with the pushed cfgversion: ack, back to noop.
var (ackStatus, ackResp) = await InformAsync(pushCfgVersion, authKey, gcm: true, captureName: "noop-after-ack.json");
using (ackResp)
{
    var type = ackResp!.RootElement.GetProperty("_type").GetString();
    Check(ackStatus == HttpStatusCode.OK && type == "noop", "7 push ack returns noop", $"HTTP {(int)ackStatus} _type={type}");
}

// 8. Force re-provision.
var provision = await client.PostAsync($"/api/devices/{macColon}/provision", content: null);
Check(provision.StatusCode == HttpStatusCode.Accepted, "8 POST provision", $"HTTP {(int)provision.StatusCode} (expect 202)");

// 9. Next inform carries the re-push.
var (repushStatus, repushResp) = await InformAsync(pushCfgVersion, authKey, gcm: true, captureName: "setparam-reprovision.json");
string repushCfgVersion;
using (repushResp)
{
    var type = repushResp!.RootElement.GetProperty("_type").GetString();
    Check(repushStatus == HttpStatusCode.OK && type == "setparam", "9 re-provision push is setparam", $"HTTP {(int)repushStatus} _type={type}");
    repushCfgVersion = repushResp.RootElement.GetProperty("cfgversion").GetString()!;
    Check(repushCfgVersion != pushCfgVersion, "9 re-push has fresh cfgversion", "cfgversion rotated");
}

// 10. Re-push acked: noop.
var (reackStatus, reackResp) = await InformAsync(repushCfgVersion, authKey, gcm: true, captureName: null);
using (reackResp)
{
    var type = reackResp!.RootElement.GetProperty("_type").GetString();
    Check(reackStatus == HttpStatusCode.OK && type == "noop", "10 re-push ack returns noop", $"HTTP {(int)reackStatus} _type={type}");
}

// 11-16. Firmware upgrade cycle (docs/firmware-upgrades.md). Requires the
// server's firmware store to hold a catalog image for USL8A; without one the
// request is refused (422) and the steps skip.
var upgradeRequest = await client.PostAsync($"/api/devices/{macColon}/upgrade", content: null);
if (upgradeRequest.StatusCode == HttpStatusCode.UnprocessableEntity)
{
    Console.WriteLine("SKIP  11-16 firmware upgrade (no catalog image for USL8A on this server)");
}
else
{
    Check(upgradeRequest.StatusCode == HttpStatusCode.Accepted, "11 POST upgrade", $"HTTP {(int)upgradeRequest.StatusCode} (expect 202)");

    // Next inform carries the trigger; the URL must be on the inform host.
    var (triggerStatus, triggerResp) = await InformAsync(repushCfgVersion, authKey, gcm: true, captureName: "upgrade-trigger.json");
    string targetVersion;
    string downloadUrl;
    using (triggerResp)
    {
        var type = triggerResp!.RootElement.GetProperty("_type").GetString();
        Check(triggerStatus == HttpStatusCode.OK && type == "upgrade", "12 inform gets upgrade trigger", $"HTTP {(int)triggerStatus} _type={type}");
        targetVersion = triggerResp.RootElement.GetProperty("version").GetString()!;
        downloadUrl = triggerResp.RootElement.GetProperty("url").GetString()!;
        var urlHost = new Uri(downloadUrl).Authority;
        Check(urlHost == new Uri(baseUrl).Authority, "12 download URL is on the inform host", urlHost);
    }

    // The device downloads the image from this server.
    var image = await client.GetAsync(downloadUrl);
    var imageBytes = await image.Content.ReadAsByteArrayAsync();
    Check(image.StatusCode == HttpStatusCode.OK && imageBytes.Length > 0, "13 image downloads", $"HTTP {(int)image.StatusCode}, {imageBytes.Length} bytes");

    // Progress rides informs as inform_as_notif payloads.
    async Task<JsonDocument?> StatusAsync()
    {
        var response = await client.GetAsync($"/api/devices/{macColon}/upgrade");
        return response.StatusCode == HttpStatusCode.OK ? JsonDocument.Parse(await response.Content.ReadAsStringAsync()) : null;
    }

    var (dlStatus, dlResp) = await InformAsync(repushCfgVersion, authKey, gcm: true, captureName: null,
        notifPayload: """{"up_type":"UpgradeReady","up_stage":"FWDownloading"}""");
    using (dlResp)
    using (var status = await StatusAsync())
    {
        var state = status?.RootElement.GetProperty("state").GetString();
        Check(dlStatus == HttpStatusCode.OK && state == "Downloading", "14 FWDownloading notif", $"HTTP {(int)dlStatus} state={state}");
    }

    var (wrStatus, _) = await InformAsync(repushCfgVersion, authKey, gcm: true, captureName: null,
        notifPayload: """{"up_type":"UpgradeReady","up_stage":"FWCheckOK"}""");
    using (var status = await StatusAsync())
    {
        var state = status?.RootElement.GetProperty("state").GetString();
        Check(wrStatus == HttpStatusCode.OK && state == "Writing", "15 FWCheckOK notif", $"HTTP {(int)wrStatus} state={state}");
    }

    // The device flashes, reboots, and informs with the new version.
    var (doneStatus, _) = await InformAsync(repushCfgVersion, authKey, gcm: true, captureName: null,
        version: targetVersion);
    using (var status = await StatusAsync())
    {
        var state = status?.RootElement.GetProperty("state").GetString();
        Check(doneStatus == HttpStatusCode.OK && state == "Done", "16 new version closes the run", $"HTTP {(int)doneStatus} state={state}");
    }
}

Console.WriteLine(failures == 0 ? "DeviceSim: ALL CHECKS PASSED" : $"DeviceSim: {failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
