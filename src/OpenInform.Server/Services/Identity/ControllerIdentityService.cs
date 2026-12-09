using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;

namespace OpenInform.Server.Services.Identity;

public sealed class ControllerIdentityService(
    OpenInformDbContext db,
    ControllerTotpService totp,
    ISecretProtector protector,
    TimeProvider time)
{
    public const string Issuer = "OpenInform";
    private static readonly SemaphoreSlim UserAdministrationLock = new(1, 1);
    private static readonly string DummyPasswordHash = ControllerPasswordHasher.Hash(
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) + "dummy");

    public async Task<ControllerUser?> AuthenticateAsync(
        string? username, string? password, CancellationToken ct)
    {
        var normalized = username?.Trim().ToLowerInvariant() ?? "";
        var candidatePassword = password ?? "";
        var user = normalized.Length is > 0 and <= 256
            ? await db.ControllerUsers.SingleOrDefaultAsync(u => u.Username == normalized, ct)
            : null;
        var valid = ControllerPasswordHasher.Verify(
            candidatePassword, user?.PasswordHash ?? DummyPasswordHash);
        if (user is null || user.DisabledAt is not null || !valid)
            return null;

        user.LastLoginAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return user;
    }

    public ClaimsPrincipal CreatePrincipal(ControllerUser user, DateTimeOffset? steppedUpAt = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role),
            new(ControllerIdentityClaimTypes.SecurityStamp, SecurityStamp(user)),
            new(ControllerIdentityClaimTypes.TotpEnabled, user.TotpEnabled ? "true" : "false"),
        };
        if (steppedUpAt is not null)
            claims.Add(new Claim(ControllerIdentityClaimTypes.SteppedUpAt,
                steppedUpAt.Value.ToUnixTimeSeconds().ToString()));
        return new ClaimsPrincipal(new ClaimsIdentity(
            claims, ControllerIdentityDefaults.AuthenticationScheme));
    }

    public static int? UserId(ClaimsPrincipal principal) =>
        int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0
            ? id
            : null;

    public static bool IsLegacyApiKey(ClaimsPrincipal principal) =>
        principal.HasClaim(ControllerIdentityClaimTypes.LegacyApiKey, "true");

    public static string SecurityStamp(ControllerUser user) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.PasswordHash)));

    public DateTimeOffset? StepUpExpiresAt(ClaimsPrincipal principal)
    {
        if (!long.TryParse(principal.FindFirstValue(ControllerIdentityClaimTypes.SteppedUpAt), out var step))
            return null;
        return DateTimeOffset.FromUnixTimeSeconds(step) + ControllerIdentityDefaults.StepUpLifetime;
    }

    public bool HasFreshStepUp(ClaimsPrincipal principal)
    {
        var expires = StepUpExpiresAt(principal);
        return expires is not null && expires > time.GetUtcNow()
               && principal.HasClaim(ControllerIdentityClaimTypes.TotpEnabled, "true");
    }

    public Task<ControllerUser?> FindUserAsync(int id, CancellationToken ct) =>
        db.ControllerUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);

    public async Task<ControllerUser> CreateUserAsync(
        ClaimsPrincipal actor, string? username, string? password, string? role, CancellationToken ct)
    {
        await UserAdministrationLock.WaitAsync(ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var first = !await db.ControllerUsers.AnyAsync(ct);
            if (!first && (IsLegacyApiKey(actor)
                           || actor.Identity?.AuthenticationType != ControllerIdentityDefaults.AuthenticationScheme
                           || !actor.IsInRole(ControllerUserRoles.SecurityAdmin)))
                throw new ControllerIdentityException(StatusCodes.Status403Forbidden,
                    "User administration requires a named SecurityAdmin session");

            var assignedRole = ValidateRole(role);
            if (first && assignedRole != ControllerUserRoles.SecurityAdmin)
                throw new ControllerIdentityException(StatusCodes.Status400BadRequest,
                    "The first user must have the SecurityAdmin role");
            if (first && !IsLegacyApiKey(actor))
                throw new ControllerIdentityException(StatusCodes.Status403Forbidden,
                    "The first SecurityAdmin user requires the legacy API key");

            var user = new ControllerUser
            {
                Username = NormalizeUsername(username),
                PasswordHash = ControllerPasswordHasher.Hash(password ?? ""),
                Role = assignedRole,
                CreatedAt = time.GetUtcNow().UtcDateTime,
            };
            db.ControllerUsers.Add(user);
            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return user;
            }
            catch (DbUpdateException)
            {
                throw new ControllerIdentityException(StatusCodes.Status409Conflict,
                    "Username is already registered");
            }
        }
        finally
        {
            UserAdministrationLock.Release();
        }
    }

    public Task<List<ControllerUser>> ListUsersAsync(CancellationToken ct) =>
        db.ControllerUsers.AsNoTracking().OrderBy(u => u.Username).ToListAsync(ct);

    public async Task<ControllerUser> UpdateUserAsync(
        int id, string? role, string? password, bool? disabled, CancellationToken ct)
    {
        await UserAdministrationLock.WaitAsync(ct);
        try
        {
            var user = await db.ControllerUsers.SingleOrDefaultAsync(u => u.Id == id, ct)
                       ?? throw NotFound();
            var newRole = role is null ? user.Role : ValidateRole(role);
            var willDisable = disabled == true;
            var removesEnabledAdmin = user.Role == ControllerUserRoles.SecurityAdmin
                                      && user.DisabledAt is null
                                      && (newRole != ControllerUserRoles.SecurityAdmin || willDisable);
            if (removesEnabledAdmin && !await db.ControllerUsers.AnyAsync(
                    u => u.Id != id && u.Role == ControllerUserRoles.SecurityAdmin
                         && u.DisabledAt == null, ct))
                throw new ControllerIdentityException(StatusCodes.Status409Conflict,
                    "At least one enabled SecurityAdmin user is required");

            user.Role = newRole;
            if (password is not null)
                user.PasswordHash = ControllerPasswordHasher.Hash(password);
            if (disabled is not null)
                user.DisabledAt = disabled.Value ? time.GetUtcNow().UtcDateTime : null;
            await db.SaveChangesAsync(ct);
            return user;
        }
        finally
        {
            UserAdministrationLock.Release();
        }
    }

    public async Task<(string Secret, string Uri)> BeginTotpEnrollmentAsync(int id, CancellationToken ct)
    {
        var user = await db.ControllerUsers.SingleOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw NotFound();
        if (user.TotpEnabled)
            throw new ControllerIdentityException(StatusCodes.Status409Conflict,
                "TOTP is already enrolled");

        var secret = totp.GenerateSecret();
        user.ProtectedTotpSecret = protector.Protect(secret);
        user.LastUsedTotpStep = null;
        await db.SaveChangesAsync(ct);
        return (secret, totp.EnrollmentUri(Issuer, user.Username, secret));
    }

    public async Task<bool> ConfirmTotpAsync(int id, string? code, CancellationToken ct)
    {
        var user = await db.ControllerUsers.SingleOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw NotFound();
        if (user.TotpEnabled || user.ProtectedTotpSecret is null)
            throw new ControllerIdentityException(StatusCodes.Status409Conflict,
                "TOTP enrollment has not been started");

        var secret = protector.Unprotect(user.ProtectedTotpSecret);
        if (!totp.TryVerify(secret, code, out var step))
            return false;
        user.TotpEnabled = true;
        user.LastUsedTotpStep = step;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> VerifyStepUpAsync(int id, string? code, CancellationToken ct)
    {
        var user = await db.ControllerUsers.SingleOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw NotFound();
        if (!user.TotpEnabled || user.ProtectedTotpSecret is null)
            throw new ControllerIdentityException(StatusCodes.Status409Conflict,
                "TOTP enrollment is required before step-up");

        var secret = protector.Unprotect(user.ProtectedTotpSecret);
        if (!totp.TryVerify(secret, code, out var step)
            || (user.LastUsedTotpStep is not null && step <= user.LastUsedTotpStep))
            return false;

        var updated = await db.ControllerUsers
            .Where(u => u.Id == id && (u.LastUsedTotpStep == null || u.LastUsedTotpStep < step))
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.LastUsedTotpStep, step), ct);
        return updated == 1;
    }

    public async Task ResetTotpAsync(int id, CancellationToken ct)
    {
        var user = await db.ControllerUsers.SingleOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw NotFound();
        user.ProtectedTotpSecret = null;
        user.TotpEnabled = false;
        user.LastUsedTotpStep = null;
        await db.SaveChangesAsync(ct);
    }

    public static string NormalizeUsername(string? username)
    {
        var normalized = username?.Trim().ToLowerInvariant() ?? "";
        if (normalized.Length is < 1 or > 64
            || normalized.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '_' and not '-' and not '@'))
            throw new ControllerIdentityException(StatusCodes.Status400BadRequest,
                "Username must contain 1 to 64 letters, digits, dots, underscores, hyphens, or @ signs");
        return normalized;
    }

    private static string ValidateRole(string? role)
    {
        if (role is ControllerUserRoles.Viewer or ControllerUserRoles.Operator or ControllerUserRoles.SecurityAdmin)
            return role;
        throw new ControllerIdentityException(StatusCodes.Status400BadRequest,
            "Role must be Viewer, Operator, or SecurityAdmin");
    }

    private static ControllerIdentityException NotFound() =>
        new(StatusCodes.Status404NotFound, "User not found");
}
