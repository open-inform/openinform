using Microsoft.EntityFrameworkCore;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Services;

namespace OpenInform.Server.Endpoints;

public static class PortProfileEndpoints
{
    public static void MapPortProfileEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/port-sites", async (OpenInformDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Sites.AsNoTracking().OrderBy(s => s.Name)
                .Select(s => new { s.Id, s.Name }).ToListAsync(ct)))
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);

        app.MapGet("/api/port-profiles", async (int siteId, OpenInformDbContext db, CancellationToken ct) =>
        {
            var profiles = await db.PortProfiles.AsNoTracking()
                .Where(p => p.SiteId == siteId)
                .OrderBy(p => p.Name)
                .ToListAsync(ct);
            return Results.Ok(profiles.Select(Response));
        }).RequireAuthorization(ControllerIdentityPolicies.Viewer);

        app.MapPost("/api/sites/{siteId:int}/port-profiles", async (
            int siteId, PortProfileRequest? request, OpenInformDbContext db, CancellationToken ct) =>
        {
            if (request?.Intent is null || string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { error = "A profile name and intent are required." });
            var site = await db.Sites.Include(s => s.Networks).FirstOrDefaultAsync(s => s.Id == siteId, ct);
            if (site is null) return Results.NotFound();
            var name = request.Name.Trim();
            if (name.Length > 64) return Results.BadRequest(new { error = "Profile names are limited to 64 characters." });
            var error = ValidateIntent(request.Intent, SiteVlans(site));
            if (error is not null) return Results.BadRequest(new { error });
            if (await db.PortProfiles.AnyAsync(p => p.SiteId == siteId && p.Name.ToLower() == name.ToLower(), ct))
                return Results.Conflict(new { error = "A profile with that name already exists for this site." });
            var profile = new PortProfile { SiteId = siteId, Name = name };
            PortIntentMapper.Apply(profile, request.Intent);
            db.PortProfiles.Add(profile);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/port-profiles/{profile.Id}", Response(profile));
        }).RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);

        app.MapPut("/api/port-profiles/{id:int}", async (
            int id, PortProfileRequest? request, OpenInformDbContext db, CancellationToken ct) =>
        {
            if (request?.Intent is null || string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { error = "A profile name and intent are required." });
            var profile = await db.PortProfiles.FindAsync([id], ct);
            if (profile is null) return Results.NotFound();
            var site = await db.Sites.Include(s => s.Networks).FirstOrDefaultAsync(s => s.Id == profile.SiteId, ct);
            if (site is null) return Results.NotFound();
            var name = request.Name.Trim();
            if (name.Length > 64) return Results.BadRequest(new { error = "Profile names are limited to 64 characters." });
            var error = ValidateIntent(request.Intent, SiteVlans(site));
            if (error is not null) return Results.BadRequest(new { error });
            if (await db.PortProfiles.AnyAsync(
                    p => p.SiteId == profile.SiteId && p.Id != id && p.Name.ToLower() == name.ToLower(), ct))
                return Results.Conflict(new { error = "A profile with that name already exists for this site." });
            profile.Name = name;
            PortIntentMapper.Apply(profile, request.Intent);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Response(profile));
        }).RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);

        app.MapDelete("/api/port-profiles/{id:int}", async (int id, OpenInformDbContext db, CancellationToken ct) =>
        {
            var profile = await db.PortProfiles.FindAsync([id], ct);
            if (profile is null) return Results.NotFound();
            var overrides = await db.Devices.Where(d => d.SiteId == profile.SiteId)
                .Select(d => d.PortOverridesJson).ToListAsync(ct);
            if (overrides.Any(json => PortIntentMapper.ParseOverrides(json)
                    .Any(o => string.Equals(o.Profile, profile.Name, StringComparison.OrdinalIgnoreCase))))
                return Results.Conflict(new { error = "The profile is still referenced by a device port." });
            db.PortProfiles.Remove(profile);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);

        app.MapGet("/api/devices/{id:int}/port-overrides", async (
            int id, OpenInformDbContext db, CancellationToken ct) =>
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            if (device is null) return Results.NotFound();
            return Results.Ok(PortIntentMapper.ParseOverrides(device.PortOverridesJson));
        }).RequireAuthorization(ControllerIdentityPolicies.Viewer);

        app.MapPut("/api/devices/{id:int}/port-overrides", async (
            int id, List<DevicePortOverride>? overrides, OpenInformDbContext db, CancellationToken ct) =>
        {
            if (overrides is null) return Results.BadRequest(new { error = "A port override list is required." });
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (device is null) return Results.NotFound();
            var siteId = device.SiteId;
            var model = DeviceModelProfile.ForModel(device.Model);
            if (model is null) return Results.BadRequest(new { error = $"No port layout is registered for {device.Model}." });
            if (overrides.Count > model.Ports.Count
                || overrides.Select(o => o.PortIdx).Distinct().Count() != overrides.Count)
                return Results.BadRequest(new { error = "Each model port may appear at most once." });
            var invalidPort = overrides.Select(o => o.PortIdx).FirstOrDefault(
                index => model.Ports.All(p => p.Idx != index));
            if (invalidPort != 0) return Results.BadRequest(new { error = $"Port {invalidPort} does not exist on {model.Model}." });
            var site = await db.Sites.Include(s => s.Networks).FirstOrDefaultAsync(s => s.Id == siteId, ct);
            if (site is null) return Results.NotFound();
            var profiles = await db.PortProfiles.Where(p => p.SiteId == siteId).ToListAsync(ct);
            var profileIntents = profiles.ToDictionary(
                p => p.Name, PortIntentMapper.ToIntent, StringComparer.OrdinalIgnoreCase);
            var siteVlans = SiteVlans(site);
            var resolved = new Dictionary<int, PortIntent>();
            foreach (var port in overrides)
            {
                PortIntent? namedProfile = null;
                if (port.Profile is not null && !profileIntents.TryGetValue(port.Profile, out namedProfile))
                    return Results.BadRequest(new { error = $"Unknown profile '{port.Profile}' for port {port.PortIdx}." });
                var effective = PortIntent.Resolve(namedProfile, port);
                var error = ValidateIntent(effective, siteVlans);
                if (error is not null) return Results.BadRequest(new { error = $"Port {port.PortIdx}: {error}" });
                resolved.Add(port.PortIdx, effective);
            }
            foreach (var (portIdx, intent) in resolved.Where(p => p.Value.OpMode == "mirror"))
            {
                var target = intent.MirrorPort!.Value;
                if (target == portIdx || model.Ports.All(p => p.Idx != target))
                    return Results.BadRequest(new { error = $"Port {portIdx}: mirror destination must be a distinct model port." });
                if (resolved.TryGetValue(target, out var targetIntent)
                    && (targetIntent.OpMode == "mirror" || targetIntent.Enabled == false))
                    return Results.BadRequest(new { error = $"Port {portIdx}: mirror destination must be an enabled switch port." });
            }
            device.PortOverridesJson = PortIntentMapper.SerializeOverrides(overrides);
            await db.SaveChangesAsync(ct);
            return Results.Ok(overrides);
        }).RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);

        app.MapGet("/api/devices/{id:int}/etherlight-colors", async (
            int id, OpenInformDbContext db, CancellationToken ct) =>
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            if (device is null) return Results.NotFound();
            return Results.Ok(new { Colors = DeviceIntentMapper.ParseEtherlightColors(device.EtherlightNetworkColorsJson) });
        }).RequireAuthorization(ControllerIdentityPolicies.Viewer);

        app.MapPut("/api/devices/{id:int}/etherlight-colors", async (
            int id, EtherlightColorsRequest? request, OpenInformDbContext db, CancellationToken ct) =>
        {
            if (request is null) return Results.BadRequest(new { error = "An etherlight color request is required." });
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (device is null) return Results.NotFound();
            if (request.Colors is not null && DeviceModelProfile.ForModel(device.Model)?.Etherlight != true)
                return Results.BadRequest(new { error = $"No etherlight support is registered for {device.Model}." });
            if (EtherlightIntent.Validate(request.Colors) is { } error)
                return Results.BadRequest(new { error });
            device.EtherlightNetworkColorsJson = DeviceIntentMapper.SerializeEtherlightColors(request.Colors);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Colors = DeviceIntentMapper.ParseEtherlightColors(device.EtherlightNetworkColorsJson) });
        }).RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);
    }

    private static HashSet<int> SiteVlans(Site site) =>
        site.Networks.Select(n => n.VlanId).Append(1).ToHashSet();

    private static string? ValidateIntent(PortIntent intent, HashSet<int> siteVlans)
    {
        var native = intent.NativeVlanId;
        if (native is < 1 or > 4094 || native is not null && !siteVlans.Contains(native.Value))
            return "The native VLAN does not exist in this site.";
        var tagged = intent.TaggedVlanIds ?? [];
        var excluded = intent.ExcludedVlanIds ?? [];
        if (tagged.Concat(excluded).Any(id => id < 1 || id > 4094 || !siteVlans.Contains(id)))
            return "Tagged and excluded VLANs must exist in this site.";
        if (tagged.Distinct().Count() != tagged.Count || excluded.Distinct().Count() != excluded.Count)
            return "VLAN lists cannot contain duplicates.";
        if (native is not null && tagged.Concat(excluded).Contains(native.Value)
            || tagged.Intersect(excluded).Any())
            return "A VLAN cannot be native, tagged, and excluded at the same time.";
        if (intent.OmitVlanMembership == true
            && (native.GetValueOrDefault() > 1 || tagged.Count > 0 || excluded.Count > 0))
            return "VLAN membership cannot be omitted while native, tagged, or excluded VLANs are set.";
        if (intent.SpeedMbps is < 1 or > 100000)
            return "Port speed must be between 1 and 100000 Mbps.";
        if (intent.SpeedMbps is not null && intent.Autoneg == true)
            return "A fixed port speed cannot be combined with autonegotiation.";
        if (intent.PoeMode is not null && intent.PoeMode is not ("auto" or "off"))
            return "PoE mode must be 'auto' or 'off'.";
        if (intent.OpMode is not null && intent.OpMode is not ("switch" or "mirror"))
            return "Operation mode must be 'switch' or 'mirror'.";
        if (intent.OpMode == "mirror")
        {
            if (intent.Enabled == false)
                return "A mirror source cannot be disabled.";
            if (intent.MirrorPort is null or <= 0)
                return "A mirror source requires a destination port.";
            if (native > 1 || tagged.Count > 0 || excluded.Count > 0)
                return "A mirror source cannot carry VLAN membership.";
        }
        else if (intent.MirrorPort is not null)
        {
            return "A mirror destination requires operation mode 'mirror'.";
        }
        return null;
    }

    private static object Response(PortProfile profile) => new
    {
        profile.Id,
        profile.SiteId,
        profile.Name,
        Intent = PortIntentMapper.ToIntent(profile),
    };

    public sealed record PortProfileRequest(string? Name, PortIntent? Intent);
    public sealed record EtherlightColorsRequest(List<DeviceEtherlightColor>? Colors);
}
