using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Services;

namespace OpenInform.Server.Endpoints;

/// <summary>
/// Firmware endpoints of docs/firmware-upgrades.md: the device-facing
/// download tree /dl/firmware-cached/{rawModel}/{version}/{file} (the path
/// layout devices are observed fetching) and the admin upgrade API
/// (POST to request, GET for status). Only images listed in the firmware
/// catalog are served.
/// </summary>
public static class FirmwareEndpoints
{
    public static void MapFirmwareEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/dl/firmware-cached/{rawModel}/{version}/{fileName}", DownloadAsync);
        app.MapGet("/api/firmware/images", ListImagesAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);

        var group = app.MapGroup("/api/devices")
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapPost("/{mac}/upgrade", RequestUpgradeAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapGet("/{mac}/upgrade", UpgradeStatusAsync);
    }

    private static async Task<IResult> DownloadAsync(
        string rawModel,
        string version,
        string fileName,
        FirmwareCatalog catalog,
        CancellationToken ct)
    {
        var image = catalog.Find(rawModel, version, fileName);
        if (image is null)
            return Results.NotFound();

        var path = catalog.ImagePath(image);
        if (!File.Exists(path))
            return Results.NotFound();

        var bytes = await File.ReadAllBytesAsync(path, ct);
        return Results.Bytes(bytes, "application/octet-stream");
    }

    private static IResult ListImagesAsync(FirmwareCatalog catalog)
    {
        return Results.Ok(catalog.List());
    }

    public sealed record UpgradeRequest(string? Version);

    private static async Task<IResult> RequestUpgradeAsync(
        string mac,
        HttpRequest request,
        OpenInformDbContext db,
        FirmwareUpgradeService upgrades,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        string? version = null;
        if (request.ContentLength is > 0)
        {
            var body = await request.ReadFromJsonAsync<UpgradeRequest>(ct);
            version = body?.Version;
        }

        var (error, upgrade) = await upgrades.RequestAsync(device, version, ct);
        return error switch
        {
            FirmwareUpgradeService.RequestError.None => Results.Accepted(value: ToStatus(upgrade!)),
            FirmwareUpgradeService.RequestError.NotAdopted
                => Results.Conflict(new { error = "Device is not adopted" }),
            FirmwareUpgradeService.RequestError.ProvisionUnacknowledged
                => Results.Conflict(new { error = "A config push is still unacknowledged" }),
            FirmwareUpgradeService.RequestError.SiteBusy
                => Results.Conflict(new { error = "Another device on this site is already upgrading" }),
            FirmwareUpgradeService.RequestError.AlreadyActive
                => Results.Conflict(new { error = "An upgrade is already active for this device" }),
            FirmwareUpgradeService.RequestError.UnknownImage
                => Results.UnprocessableEntity(new { error = "No catalog image for this model/version (or file missing from the store)" }),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private static async Task<IResult> UpgradeStatusAsync(
        string mac,
        OpenInformDbContext db,
        FirmwareUpgradeService upgrades,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        var upgrade = await upgrades.LatestForDeviceAsync(device.Id, ct);
        return upgrade is null ? Results.NotFound() : Results.Ok(ToStatus(upgrade));
    }

    private static object ToStatus(FirmwareUpgrade u) => new
    {
        u.Id,
        u.TargetVersion,
        u.RawModel,
        u.FileName,
        state = u.State.ToString(),
        u.FailureReason,
        u.RequestedAt,
        u.StateEnteredAt,
        u.CompletedAt,
    };
}
