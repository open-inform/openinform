using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Core.Adoption;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;
using OpenInform.Server.Security;
using OpenInform.Server.Services;
using OpenInform.Unifi;

namespace OpenInform.Server.Endpoints;

/// <summary>
/// The co-located UniFi neighbor controller (docs/neighbor-migration.md):
/// a read-only shadow of its device list plus the per-device OpenInform
/// adoption seed. The repoint uses the neighbor session API when credentials
/// are configured and otherwise returns manual instructions. Disabled unless
/// UnifiNeighbor:Enabled.
/// </summary>
public static class UnifiNeighborEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapUnifiNeighborEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/unifi-neighbor")
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapGet("/status", GetStatusAsync);
        group.MapGet("/devices", ListDevicesAsync);
        group.MapPost("/devices/{mac}/move", MoveDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPost("/devices/{mac}/import", ImportDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
    }

    /// <summary>Enabled state plus the neighbor inform URL ("move to UniFi" target), for the GUI.</summary>
    private static Task<IResult> GetStatusAsync(
        IOptions<UnifiNeighborOptions> neighborOptions,
        IOptions<OpenInformOptions> options,
        CancellationToken ct)
    {
        var enabled = neighborOptions.Value.Enabled;
        return Task.FromResult<IResult>(Results.Ok(new
        {
            enabled,
            informUrl = enabled ? ResolveNeighborInformUrl(neighborOptions.Value, options.Value) : null,
        }));
    }

    /// <summary>The neighbor's inform URL: configured, or ours with the port swapped to the unifi extras' 8080.</summary>
    internal static string? ResolveNeighborInformUrl(UnifiNeighborOptions neighbor, OpenInformOptions options)
    {
        if (neighbor.InformUrl is not null)
            return neighbor.InformUrl;
        if (options.InformUrl is not null && Uri.TryCreate(options.InformUrl, UriKind.Absolute, out var uri))
            return new UriBuilder(uri) { Port = 8080 }.Uri.ToString();
        return null;
    }

    /// <summary>Sanitized device view: x_authkey never leaves the server.</summary>
    public sealed record NeighborDeviceSummary(
        string Mac, string? Name, string? Model, string? ModelDisplay, string? Ip,
        string? FirmwareVersion, bool Adopted, DateTime? LastSeen, string? InformUrl);

    public sealed record MoveRequest(string? InformUrl);

    private static async Task<IResult> ListDevicesAsync(
        IOptions<UnifiNeighborOptions> neighborOptions,
        IUnifiNeighborDb neighbor,
        CancellationToken ct)
    {
        if (!neighborOptions.Value.Enabled)
            return Results.Json(new { error = "UniFi neighbor integration is disabled (UnifiNeighbor:Enabled)" }, statusCode: 503);

        var devices = await neighbor.ListDevicesAsync(ct);
        return Results.Ok(devices.Select(d => new NeighborDeviceSummary(
            d.Mac, d.Name, d.Model, d.ModelDisplay, d.Ip, d.FirmwareVersion, d.Adopted, d.LastSeen, d.InformUrl)));
    }

    private static async Task<IResult> MoveDeviceAsync(
        string mac,
        MoveRequest? moveRequest,
        IOptions<UnifiNeighborOptions> neighborOptions,
        IOptions<OpenInformOptions> options,
        IUnifiNeighborDb neighbor,
        IUnifiControllerApi controllerApi,
        OpenInformDbContext db,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var logger = loggerFactory.CreateLogger("OpenInform.UnifiNeighbor");
        if (!neighborOptions.Value.Enabled)
            return Results.Json(new { error = "UniFi neighbor integration is disabled (UnifiNeighbor:Enabled)" }, statusCode: 503);
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        string? explicitRepointUrl = null;
        if (moveRequest?.InformUrl is not null)
        {
            if (!Uri.TryCreate(moveRequest.InformUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment))
                return Results.BadRequest(new { error = "informUrl must be an absolute HTTP(S) URL without credentials, query, or fragment" });
            explicitRepointUrl = moveRequest.InformUrl;
        }

        var theirs = await neighbor.FindByMacAsync(ToColonMac(normalized), ct);
        if (theirs is null)
            return Results.NotFound(new { error = "Device not found on the UniFi controller" });
        if (!theirs.Adopted || theirs.AuthkeyHex is null)
            return Results.Conflict(new { error = "Device is not adopted on the UniFi side (no authkey to import)" });
        if (await db.Devices.AnyAsync(d => d.MAC == normalized, ct))
            return Results.Conflict(new { error = "Device is already known to this controller" });

        // Key-import seed (proven manually 2026-09-21): the device keeps its
        // current authkey - it is NOT rotated on move-in. Its arrival on our
        // inform URL completes the adoption by key match (the state machine
        // treats "informing with the stored key while ADOPTING" as done), so
        // no Adopt click and no adoption setparam are needed after the
        // repoint. CfgVersion is seeded from the UniFi side so the arrival
        // inform matches and no spurious resync setparam fires.
        await SeedPendingDeviceAsync(db, normalized, theirs, existing: null, ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("dev[{Mac}] move-in seeded from UniFi neighbor (key-import)", normalized);

        // Auto-repoint when admin credentials are configured: devmgr
        // "migrate" on the UniFi side makes the device inform us directly
        // (API-proven 2026-09-24), no UniFi UI step. The migrate URL targets
        // the inform_ip the device already reaches this box on - per-island
        // correct on multi-homed boxes. A repoint failure does not fail the
        // move: the manual UI step remains as the fallback.
        var neighborOpts = neighborOptions.Value;
        var repointUrl = explicitRepointUrl ?? ResolveRepointUrl(theirs, options.Value);
        var credsConfigured = !string.IsNullOrEmpty(neighborOpts.AdminUser)
                              && !string.IsNullOrEmpty(neighborOpts.AdminPassword);
        string? repointError = null;
        if (credsConfigured && repointUrl is not null)
        {
            try
            {
                await controllerApi.RepointDeviceAsync(neighborOpts.Site, ToColonMac(normalized), repointUrl, ct);
                logger.LogInformation("dev[{Mac}] repointed at {InformUrl} via devmgr migrate", normalized, repointUrl);
            }
            catch (Exception ex)
            {
                repointError = ex.Message;
                logger.LogWarning("dev[{Mac}] auto-repoint failed: {Error}", normalized, ex.Message);
            }
        }
        var repointed = repointError is null && credsConfigured && repointUrl is not null;

        var (host, port) = ParseHostPort(options.Value.InformUrl);
        return Results.Accepted(value: new
        {
            mac = normalized,
            state = nameof(DeviceState.Pending),
            repoint = new
            {
                attempted = credsConfigured && repointUrl is not null,
                succeeded = repointed,
                url = repointUrl,
                error = repointError,
            },
            instructions = repointed
                ? "The UniFi controller has been told to send the device here. It will arrive " +
                  "within a minute or two and be adopted automatically; its UniFi record can " +
                  "then be forgotten there."
                : $"In the UniFi UI: open the device, Settings > Override Inform Host, " +
                  $"set host {host ?? "<this-controller>"} and port {port}. The device will inform this controller " +
                  $"and be adopted automatically; its UniFi record can then be forgotten there.",
        });
    }

    public sealed record ImportRequest(
        string AuthkeyHex, string? CfgVersion, string? Name, string? Model,
        string? ModelDisplay, string? Ip, string? FirmwareVersion,
        JsonElement? ApMigrationProfile);

    private static async Task<IResult> ImportDeviceAsync(
        string mac, ImportRequest? request, OpenInformDbContext db,
        ISecretProtector secretProtector, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });
        if (request is null)
            return Results.BadRequest(new { error = "Import data is required" });
        try
        {
            if (request.AuthkeyHex is null || request.AuthkeyHex.Length != 32)
                throw new FormatException();
            Convert.FromHexString(request.AuthkeyHex);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentNullException)
        {
            return Results.BadRequest(new { error = "authkeyHex must be 32 hexadecimal characters" });
        }

        ApMigrationProfile? apProfile = null;
        if (request.ApMigrationProfile is { } profileElement
            && profileElement.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            try
            {
                apProfile = profileElement.Deserialize<ApMigrationProfile>(JsonOptions)
                    ?? throw new ArgumentException("AP migration profile is required.");
                apProfile.Validate();
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }
        var isU7Pro = string.Equals(request.Model, "U7PRO", StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.ModelDisplay, "U7-Pro", StringComparison.OrdinalIgnoreCase);
        if (isU7Pro && apProfile is null)
            return Results.BadRequest(new { error = "U7PRO import requires its per-device AP migration profile" });
        if (!isU7Pro && apProfile is not null)
            return Results.BadRequest(new { error = "AP migration profile does not match the imported model" });

        var existing = await db.Devices.SingleOrDefaultAsync(d => d.MAC == normalized, ct);
        if (existing is not null &&
            (existing.ReleasePendingAt is null || !existing.ReleasePreserveAuthkey
             || !string.Equals(existing.AuthkeyHex, request.AuthkeyHex, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { error = "Device is already known to this controller" });

        var theirs = new UnifiNeighborDevice(
            normalized, request.Name, request.Model, request.ModelDisplay,
            request.Ip, request.FirmwareVersion, Adopted: true, LastSeen: null,
            InformUrl: null, request.CfgVersion, request.AuthkeyHex);
        var device = await SeedPendingDeviceAsync(db, normalized, theirs, existing, ct);
        device.ProtectedApMigrationProfile = apProfile is null
            ? null
            : secretProtector.Protect(JsonSerializer.Serialize(apProfile, JsonOptions));
        await db.SaveChangesAsync(ct);
        loggerFactory.CreateLogger("OpenInform.UnifiNeighbor")
            .LogInformation("dev[{Mac}] migration import seeded with preserved key", normalized);
        return Results.Accepted(value: new
        {
            mac = normalized,
            state = nameof(DeviceState.Pending),
            apMigrationProfile = apProfile is not null,
        });
    }

    private static async Task<Device> SeedPendingDeviceAsync(
        OpenInformDbContext db, string normalized, UnifiNeighborDevice theirs,
        Device? existing, CancellationToken ct)
    {
        var device = existing ?? new Device { MAC = normalized };
        device.Site = await DefaultSite.GetOrCreateAsync(db, ct);
        device.State = DeviceState.Pending;
        device.AdoptedAt = null;
        device.AuthkeyHex = theirs.AuthkeyHex;
        device.CfgVersion = theirs.CfgVersion;
        device.Model = theirs.Model;
        device.ModelDisplay = theirs.ModelDisplay;
        device.FirmwareVersion = theirs.FirmwareVersion;
        device.IpAddress = theirs.Ip;
        device.Name = theirs.Name;
        device.ReleasePendingAt = null;
        device.ReleaseInformUrl = null;
        device.ReleasePreserveAuthkey = false;
        device.ProvisionPending = false;
        device.ProvisionAckPending = false;
        device.LastPushedSystemCfg = null;
        if (existing is null) db.Devices.Add(device);
        return device;
    }

    /// <summary>
    /// The inform URL the device should be migrated to: the inform_ip it
    /// already reaches this box on (per-island correct), our configured
    /// inform URL's host otherwise; port always ours.
    /// </summary>
    internal static string? ResolveRepointUrl(UnifiNeighborDevice theirs, OpenInformOptions options)
    {
        var (_, port) = ParseHostPort(options.InformUrl);
        if (theirs.InformIp is not null)
            return BuildInformUrl(theirs.InformIp, port);
        var (host, _) = ParseHostPort(options.InformUrl);
        return host is null ? null : BuildInformUrl(host, port);
    }

    private static string BuildInformUrl(string host, int port) =>
        new UriBuilder(Uri.UriSchemeHttp, host, port, "inform").Uri.GetLeftPart(UriPartial.Path);

    private static string ToColonMac(string normalized) =>
        string.Join(':', Enumerable.Range(0, 6).Select(i => normalized.Substring(i * 2, 2)));

    private static (string? Host, int Port) ParseHostPort(string? informUrl)
    {
        if (informUrl is not null && Uri.TryCreate(informUrl, UriKind.Absolute, out var uri))
            return (uri.DnsSafeHost, uri.Port);
        return (null, 8081);
    }
}
