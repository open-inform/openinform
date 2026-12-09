using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenInform.Core.Adoption;
using OpenInform.Data;
using OpenInform.Server.Services;
using OpenInform.Server.Services.SshHardening;

namespace OpenInform.Server.Endpoints;

public static class SshHardeningEndpoints
{
    public const string StepUpPolicy = "SecurityAdminStepUp";

    public static void MapSshHardeningEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/devices/{mac}/ssh/hardening");
        group.MapGet("", GetStatusAsync);
        group.MapGet("/plan", GetPlanAsync);
        group.MapPost("", StartAsync).RequireAuthorization(StepUpPolicy);
        group.MapPost("/cancel", CancelAsync).RequireAuthorization(StepUpPolicy);
    }

    private static async Task<IResult> GetPlanAsync(
        string mac,
        string? controllerCidr,
        [FromServices] SshHardeningOrchestrator orchestrator,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await orchestrator.GetPlanAsync(mac, controllerCidr, cancellationToken));
        }
        catch (SshHardeningRequestException exception)
        {
            return RequestError(exception);
        }
    }

    private static async Task<IResult> StartAsync(
        string mac,
        [FromBody] SshHardeningStartRequest? request,
        HttpContext httpContext,
        [FromServices] ISshHardeningJobs jobs,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return Results.BadRequest(new { error = "A hardening request is required." });
        }

        var userId = GetUserId(httpContext.User);
        if (userId is null)
        {
            return Results.Forbid();
        }

        try
        {
            var job = await jobs.StartAsync(mac, userId.Value, request, cancellationToken);
            return Results.Accepted($"/api/devices/{job.DeviceMac}/ssh/hardening", job);
        }
        catch (SshHardeningRequestException exception)
        {
            return RequestError(exception);
        }
    }

    private static async Task<IResult> GetStatusAsync(
        string mac,
        [FromServices] OpenInformDbContext db,
        CancellationToken cancellationToken)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
        {
            return Results.BadRequest(new { error = "Invalid MAC address" });
        }

        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.MAC == normalized, cancellationToken);
        if (device is null)
        {
            return Results.NotFound();
        }

        var job = await db.SshHardeningJobs.AsNoTracking()
            .Where(j => j.DeviceId == device.Id)
            .OrderByDescending(j => j.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return job is null ? Results.NotFound() : Results.Ok(SshHardeningJobView.From(job, device.MAC));
    }

    private static async Task<IResult> CancelAsync(
        string mac,
        [FromServices] ISshHardeningJobs jobs,
        CancellationToken cancellationToken)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
        {
            return Results.BadRequest(new { error = "Invalid MAC address" });
        }

        try
        {
            return Results.Accepted(value: await jobs.CancelAsync(normalized, cancellationToken));
        }
        catch (SshHardeningRequestException exception)
        {
            return RequestError(exception);
        }
    }

    private static int? GetUserId(ClaimsPrincipal principal) =>
        int.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId) && userId > 0
            ? userId
            : null;

    private static IResult RequestError(SshHardeningRequestException exception) =>
        Results.Json(new { error = exception.Message }, statusCode: exception.StatusCode);
}
