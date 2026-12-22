using Microsoft.EntityFrameworkCore;
using OpenInform.Core.Adoption;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Services;

namespace OpenInform.Server.Endpoints;

public static class DeviceUplinkEndpoints
{
    public static void MapDeviceUplinkEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/devices/{mac}/uplink");
        group.MapGet("/", GetAsync).RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapPut("/", ConfigureAsync).RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPost("/mode", ModeAsync).RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPost("/rollback", RollbackAsync).RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPost("/rearm", RearmAsync).RequireAuthorization(ControllerIdentityPolicies.Operator);
    }

    private static async Task<IResult> GetAsync(
        string mac,
        OpenInformDbContext db,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();
        var uplink = await db.DeviceUplinks.AsNoTracking().SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);
        if (uplink is null)
            return Results.NotFound();

        return Results.Ok(new
        {
            boxId = uplink.BoxId,
            interfaceName = uplink.InterfaceName,
            desiredMode = uplink.DesiredMode,
            acknowledgedMode = uplink.AcknowledgedMode,
            informUrl = uplink.InformUrl,
            recoveryInformUrl = uplink.RecoveryInformUrl,
            pendingInformUrl = uplink.PendingInformUrl,
            provisionPending = device.ProvisionPending,
            provisionAckPending = device.ProvisionAckPending,
            lease = uplink.LeaseAddress is null ? null : new
            {
                address = uplink.LeaseAddress,
                prefixLength = uplink.LeasePrefixLength,
                gateway = uplink.LeaseGateway,
                @event = uplink.LeaseEvent,
                generation = uplink.LastGeneration,
            },
            rollback = new
            {
                required = uplink.RollbackRequired,
                state = uplink.RollbackState,
                generation = uplink.RollbackGeneration,
                reason = uplink.RollbackReason,
                requestedAt = uplink.RollbackRequestedAt,
                acknowledgedAt = uplink.RollbackAcknowledgedAt,
                lastError = uplink.RollbackLastError,
            },
        });
    }

    private static async Task<IResult> ConfigureAsync(
        string mac,
        UplinkConfigurationRequest request,
        OpenInformDbContext db,
        UplinkService uplinks,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });
        var device = await db.Devices.SingleOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        var result = await uplinks.ConfigureAsync(device, request, ct);
        return result.Error is not null
            ? Error(result)
            : Results.Ok(new { configured = true, provisionQueued = device.ProvisionPending });
    }

    private static async Task<IResult> ModeAsync(
        string mac,
        UplinkModeRequest request,
        OpenInformDbContext db,
        UplinkService uplinks,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });
        var device = await db.Devices.SingleOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        var result = await uplinks.RequestModeAsync(device, request.Mode, ct);
        return result.Error is not null
            ? Error(result)
            : Results.Accepted(value: new { desiredMode = request.Mode, provisionQueued = device.ProvisionPending });
    }

    private static async Task<IResult> RollbackAsync(
        string mac,
        OpenInformDbContext db,
        UplinkService uplinks,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });
        var device = await db.Devices.SingleOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        var result = await uplinks.RollbackAsync(device, ct);
        return result.Error is not null
            ? Error(result)
            : Results.Accepted(value: new { rollbackQueued = true, provisionQueued = device.ProvisionPending });
    }

    private static async Task<IResult> RearmAsync(
        string mac,
        OpenInformDbContext db,
        UplinkService uplinks,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });
        var device = await db.Devices.SingleOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();
        var result = await uplinks.RearmAsync(device, ct);
        return result.Error is not null
            ? Error(result)
            : Results.Ok(new { rearmed = true });
    }

    private static IResult Error(UplinkResult result) =>
        Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
}
