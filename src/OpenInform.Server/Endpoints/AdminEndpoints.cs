using Microsoft.EntityFrameworkCore;
using OpenInform.Core.Adoption;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Services;

namespace OpenInform.Server.Endpoints;

/// <summary>Thin JSON view over a Device row for the future admin UI.</summary>
public sealed record DeviceSummary(
    int Id,
    int SiteId,
    string Mac,
    string? Name,
    string? Model,
    string? ModelDisplay,
    string? FirmwareVersion,
    string? IpAddress,
    string State,
    DateTime? AdoptedAt,
    DateTime? LastInformAt);

/// <summary>Admin device API; AdminApiKeyMiddleware protects every route.</summary>
public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/devices")
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapGet("/", ListDevicesAsync);
        group.MapGet("/{mac}", GetDeviceAsync);
        group.MapPost("/{mac}/adopt", AdoptDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPost("/{mac}/provision", ProvisionDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPut("/{mac}/name", RenameDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPost("/{mac}/release", ReleaseDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapPost("/{mac}/migrate", MigrateDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapDelete("/{mac}", RemoveDeviceAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        group.MapGet("/{mac}/config", GetDeviceConfigAsync);
        group.MapPost("/{mac}/config/push", PushDeviceConfigAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);

        app.MapGet("/api/settings/autoadopt", GetAutoadoptAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
        app.MapPut("/api/settings/autoadopt", SetAutoadoptAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Operator);
        app.MapGet("/api/supported-models", ListSupportedModels)
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
    }

    /// <summary>The config viewer: what a provision push would contain right now, rendered fresh from site intent.</summary>
    private static async Task<IResult> GetDeviceConfigAsync(
        string mac,
        OpenInformDbContext db,
        ProvisionService provision,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        var push = await provision.BuildIntendedPushAsync(device, ct);
        if (push is null)
            return Results.UnprocessableEntity(new { error = $"No captured config profile for model {device.ModelDisplay ?? device.Model ?? "unknown"}" });
        return Results.Ok(new { systemCfg = push.SystemCfg, switchportCfg = push.SwitchportCfg });
    }

    /// <summary>
    /// One-shot push of operator-edited config text: queued verbatim for the
    /// device's next inform, then forgotten - the next re-provision
    /// regenerates from site intent. Adopted devices only.
    /// </summary>
    private static async Task<IResult> PushDeviceConfigAsync(
        string mac,
        ConfigPushRequest? body,
        OpenInformDbContext db,
        ProvisionService provision,
        Services.SshHardening.ISshProvisioningPolicy sshPolicy,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();
        if (device.AdoptedAt is null)
            return Results.Conflict(new { error = "Device is not adopted" });
        if ((await sshPolicy.EvaluateAsync(device.Id, ct)).PreserveHardenedSsh)
            return Results.Conflict(new { error = "SSH hardening is active; manual configuration pushes are blocked" });
        if (!ProvisionService.IsWellFormedCfgText(body?.SystemCfg)
            || (body!.SwitchportCfg is not null && !ProvisionService.IsWellFormedCfgText(body.SwitchportCfg)))
            return Results.BadRequest(new { error = "Every non-empty, non-comment line must be key=value" });

        provision.QueueCustomPush(device, body.SystemCfg!, body.SwitchportCfg);
        await db.SaveChangesAsync(ct);
        return Results.Accepted(value: new { mac = normalized, queued = true });
    }

    public sealed record ConfigPushRequest(string? SystemCfg, string? SwitchportCfg);

    /// <summary>The model catalog, for the GUI's supported-devices help popup.</summary>
    private static IResult ListSupportedModels()
    {
        var models = DeviceModelProfile.KnownModels
            .GroupBy(kv => kv.Value.Model)
            .Select(g =>
            {
                var p = g.First().Value;
                var kind = p.Kind switch
                {
                    DeviceModelKind.AccessPoint => "Access point",
                    DeviceModelKind.MobileBroadband => "Mobile broadband (simulation only)",
                    DeviceModelKind.SwitchLegacy => "Switch (legacy)",
                    _ when p.Esp32Classic => "Switch (ESP32)",
                    _ => "Switch",
                };
                return new
                {
                    model = g.Key,
                    reportedAs = g.Select(kv => kv.Key).OrderBy(k => k).ToArray(),
                    kind,
                    ports = p.Ports.Count,
                    radios = p.Radios.Count,
                };
            })
            .OrderBy(m => m.model);
        return Results.Ok(models);
    }

    /// <summary>A device whose last inform is this fresh is considered online.</summary>
    private static readonly TimeSpan OnlineWindow = TimeSpan.FromSeconds(90);

    public sealed record AutoadoptRequest(bool Enabled);

    private static async Task<IResult> GetAutoadoptAsync(RuntimeSettings settings, CancellationToken ct)
        => Results.Ok(new { enabled = await settings.GetBoolAsync(RuntimeSettings.AutoadoptKey, ct) });

    private static async Task<IResult> SetAutoadoptAsync(
        AutoadoptRequest body, RuntimeSettings settings, CancellationToken ct)
    {
        await settings.SetBoolAsync(RuntimeSettings.AutoadoptKey, body.Enabled, ct);
        return Results.Ok(new { enabled = body.Enabled });
    }

    private static Task<IResult> ReleaseDeviceAsync(
        string mac, ReleaseRequest? body, OpenInformDbContext db, CancellationToken ct) =>
        RepointDeviceAsync(mac, body?.InformUrl, preserveAuthkey: false, db, ct);

    private static Task<IResult> MigrateDeviceAsync(
        string mac, MigrationRequest? body, OpenInformDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body?.InformUrl))
            return Task.FromResult(Results.BadRequest(new { error = "informUrl is required" }));
        return RepointDeviceAsync(mac, body.InformUrl, preserveAuthkey: true, db, ct);
    }

    private static async Task<IResult> RepointDeviceAsync(
        string mac, string? informUrl, bool preserveAuthkey, OpenInformDbContext db, CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();
        if (device.AdoptedAt is null)
            return Results.Conflict(new { error = "Device is not adopted" });
        if (!IsOnline(device))
            return Results.Conflict(new { error = "Device is offline; repointing requires one more inform" });
        if (informUrl is { } target
            && (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != "http"))
            return Results.BadRequest(new { error = "informUrl must be an absolute http:// URL" });

        device.ReleasePendingAt = DateTime.UtcNow;
        device.ReleaseInformUrl = informUrl;
        device.ReleasePreserveAuthkey = preserveAuthkey;
        await db.SaveChangesAsync(ct);
        return Results.Accepted(value: new
        {
            mac = normalized,
            releasing = !preserveAuthkey,
            migrating = preserveAuthkey,
            targetInformUrl = device.ReleaseInformUrl,
        });
    }

    public sealed record ReleaseRequest(string? InformUrl);
    public sealed record MigrationRequest(string? InformUrl);

    private static async Task<IResult> RemoveDeviceAsync(
        string mac,
        OpenInformDbContext db,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();
        if (device.AdoptedAt is not null && IsOnline(device))
            return Results.Conflict(new { error = "Device is online; use release (POST .../release) instead" });

        // Plain removal for offline/dead devices: the record goes away; an
        // adopted device that ever comes back will inform with a key we no
        // longer know and stay rejected until factory-reset - that is the
        // documented trade-off of removing over releasing.
        db.Devices.Remove(device);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static bool IsOnline(Device device)
        => device.LastInformAt is { } last && DateTime.UtcNow - last < OnlineWindow;

    public sealed record RenameRequest(string? Name);

    private static async Task<IResult> RenameDeviceAsync(
        string mac,
        RenameRequest body,
        OpenInformDbContext db,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        var name = body.Name?.Trim();
        if (name is { Length: > 128 })
            return Results.BadRequest(new { error = "Name too long (max 128)" });

        device.Name = name is { Length: > 0 } ? name : null;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { mac = normalized, device.Name });
    }

    private static async Task<IResult> ListDevicesAsync(OpenInformDbContext db, CancellationToken ct)
    {
        var devices = await db.Devices.AsNoTracking().OrderBy(d => d.MAC).ToListAsync(ct);
        return Results.Ok(devices.Select(ToSummary));
    }

    private static async Task<IResult> GetDeviceAsync(string mac, OpenInformDbContext db, CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        return device is null ? Results.NotFound() : Results.Ok(ToSummary(device));
    }

    private static async Task<IResult> AdoptDeviceAsync(
        string mac,
        OpenInformDbContext db,
        AdoptionIntentStore intents,
        ProvisionService provision,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        // The Adopt click: open the 120 s ADOPTING window; nothing is sent to
        // the device, adoption completes on its next inform (doc 05, step 2).
        var deadline = intents.BeginAdopt(normalized, AdoptionStateMachine.AdoptingWindow);
        device.State = DeviceState.Adopting;

        // Queue the initial config push: it goes out on the first routine
        // inform after adoption completes.
        await provision.RecomputeAsync(device, ct);
        await db.SaveChangesAsync(ct);

        return Results.Accepted(value: new
        {
            mac = normalized,
            state = nameof(DeviceState.Adopting),
            adoptingDeadline = deadline,
            provisionQueued = device.ProvisionPending,
        });
    }

    private static async Task<IResult> ProvisionDeviceAsync(
        string mac,
        OpenInformDbContext db,
        ProvisionService provision,
        CancellationToken ct)
    {
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });

        var device = await db.Devices.FirstOrDefaultAsync(d => d.MAC == normalized, ct);
        if (device is null)
            return Results.NotFound();

        // Force re-push: recompute the intended config from the site intent
        // and mark the device; the next inform carries the setparam.
        await provision.RecomputeAsync(device, ct);
        await db.SaveChangesAsync(ct);

        return Results.Accepted(value: new
        {
            mac = normalized,
            provisionQueued = device.ProvisionPending,
        });
    }

    private static DeviceSummary ToSummary(Device d) => new(
        d.Id,
        d.SiteId,
        d.MAC,
        d.Name,
        d.Model,
        d.ModelDisplay,
        d.FirmwareVersion,
        d.IpAddress,
        d.State.ToString(),
        d.AdoptedAt,
        d.LastInformAt);
}
