using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services;
using OpenInform.Server.Services.SshTerminal;

namespace OpenInform.Server.Endpoints;

public static class SshTerminalEndpoints
{
    public const int MaximumReasonLength = 256;

    public sealed record GrantRequest(string? Reason);

    public static IEndpointRouteBuilder MapSshTerminalEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/devices/{mac}/ssh/grants", CreateGrantAsync)
            .RequireAuthorization(SshTerminalIdentity.StepUpPolicy);
        app.MapGet("/api/ssh/terminal", OpenTerminalAsync)
            .RequireAuthorization(SshTerminalIdentity.StepUpPolicy);
        return app;
    }

    private static async Task<IResult> CreateGrantAsync(
        string mac,
        GrantRequest? body,
        HttpContext context,
        OpenInformDbContext db,
        SshTerminalGrantStore grants,
        IOptions<SshTerminalOptions> options,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
            return Results.NotFound();
        if (!SshTerminalIdentity.TryGetPrincipal(context.User, out var principal))
            return Results.Unauthorized();
        var reason = body?.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > MaximumReasonLength || reason.Any(char.IsControl))
            return Results.BadRequest(new { error = $"Reason must contain 1 to {MaximumReasonLength} printable characters." });
        if (!MacAddress.TryNormalize(mac, out var normalized))
            return Results.BadRequest(new { error = "Invalid MAC address" });
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.MAC == normalized, cancellationToken);
        if (device is null)
            return Results.NotFound();
        var user = await db.ControllerUsers.AsNoTracking().SingleOrDefaultAsync(
            u => u.Id == principal!.Id && u.DisabledAt == null, cancellationToken);
        if (user is null || user.Role != ControllerUserRoles.SecurityAdmin || user.Username != principal!.Username)
            return Results.Forbid();

        var ticket = grants.CreateTicket(user.Id, user.Username, device, reason);
        return Results.Ok(new { ticket = ticket.Token, expiresAt = ticket.ExpiresAt });
    }

    private static async Task<IResult> OpenTerminalAsync(
        string? ticket,
        HttpContext context,
        SshTerminalGrantStore grants,
        SshTerminalService terminal,
        IOptions<SshTerminalOptions> options)
    {
        if (!options.Value.Enabled)
            return Results.NotFound();
        if (!SshTerminalIdentity.TryGetPrincipal(context.User, out var principal))
            return Results.Unauthorized();
        if (!context.WebSockets.IsWebSocketRequest || !context.Request.IsHttps || !HasStrictOrigin(context))
            return Results.BadRequest(new { error = "A same-origin secure WebSocket request is required." });
        if (!grants.TryConsume(ticket, principal!.Id, out var grant))
            return Results.BadRequest(new { error = "The terminal grant is invalid, expired, or already used." });

        await terminal.RunAsync(grant!, context);
        return Results.Empty;
    }

    private static bool HasStrictOrigin(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("Origin", out var values) || values.Count != 1 ||
            !Uri.TryCreate(values[0], UriKind.Absolute, out var origin) ||
            origin.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(origin.UserInfo) ||
            !string.IsNullOrEmpty(origin.Query) || !string.IsNullOrEmpty(origin.Fragment) ||
            origin.AbsolutePath != "/" || !string.Equals(origin.Host, context.Request.Host.Host, StringComparison.OrdinalIgnoreCase))
            return false;
        var requestPort = context.Request.Host.Port ?? 443;
        return origin.Port == requestPort;
    }
}
