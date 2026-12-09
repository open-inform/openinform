using System.Security.Claims;

namespace OpenInform.Server.Services.SshTerminal;

public sealed record SshTerminalPrincipal(int Id, string Username);

public static class SshTerminalIdentity
{
    public const string StepUpPolicy = "SecurityAdminStepUp";

    public static bool TryGetPrincipal(ClaimsPrincipal user, out SshTerminalPrincipal? principal)
    {
        principal = null;
        if (user.Identity?.IsAuthenticated != true)
            return false;
        var idValue = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        var username = user.FindFirstValue(ClaimTypes.Name) ?? user.FindFirstValue("name") ?? user.Identity.Name;
        if (!int.TryParse(idValue, out var id) || id <= 0 ||
            string.IsNullOrWhiteSpace(username) || username.Length > 64)
            return false;
        principal = new(id, username);
        return true;
    }
}
