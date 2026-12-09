using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Services.Identity;

namespace OpenInform.Server.Endpoints;

public static class IdentityEndpoints
{
    public static void MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth");
        group.AddEndpointFilter((endpointContext, next) =>
        {
            endpointContext.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(endpointContext);
        });
        group.MapPost("/login", LoginAsync).AllowAnonymous();
        group.MapPost("/logout", LogoutAsync).AllowAnonymous();
        group.MapGet("/me", MeAsync).RequireAuthorization(ControllerIdentityPolicies.Viewer);

        group.MapGet("/users", ListUsersAsync)
            .RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);
        group.MapPost("/users", CreateUserAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapPatch("/users/{id:int}", UpdateUserAsync)
            .RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);
        group.MapDelete("/users/{id:int}/totp", ResetTotpAsync)
            .RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);

        group.MapPost("/totp/enrollment", EnrollTotpAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapPost("/totp/confirmation", ConfirmTotpAsync)
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapPost("/step-up", StepUpAsync)
            .RequireAuthorization(ControllerIdentityPolicies.SecurityAdmin);
    }

    public sealed record LoginRequest(string? Username, string? Password);
    public sealed record CreateUserRequest(string? Username, string? Password, string? Role);
    public sealed record UpdateUserRequest(string? Role, string? Password, bool? Disabled);
    public sealed record TotpRequest(string? Code);

    private static Task<IResult> LoginAsync(
        LoginRequest? body,
        HttpContext context,
        ControllerIdentityService identity,
        ControllerLoginThrottle throttle,
        CancellationToken ct) => GuardAsync(async () =>
    {
        var key = ThrottleKey("login", body?.Username, context);
        if (Throttled(throttle.RetryAfter(key)) is { } throttled)
            return throttled;

        var user = await identity.AuthenticateAsync(body?.Username, body?.Password, ct);
        if (user is null)
        {
            var retry = throttle.RecordFailure(key);
            return Throttled(retry) ?? Results.Json(
                new { error = "Invalid username or password" }, statusCode: StatusCodes.Status401Unauthorized);
        }

        throttle.Reset(key);
        await SignInAsync(context, identity, user);
        return Results.Ok(UserView(user, identity, context.User, "cookie"));
    });

    private static async Task<IResult> LogoutAsync(HttpContext context, CancellationToken _)
    {
        await context.SignOutAsync(ControllerIdentityDefaults.AuthenticationScheme,
            new AuthenticationProperties { IsPersistent = false });
        return Results.NoContent();
    }

    private static Task<IResult> MeAsync(
        HttpContext context,
        ControllerIdentityService identity,
        CancellationToken ct) => GuardAsync(async () =>
    {
        if (ControllerIdentityService.IsLegacyApiKey(context.User))
            return Results.Ok(new
            {
                authentication = "apiKey",
                id = (int?)null,
                username = (string?)null,
                role = ControllerUserRoles.SecurityAdmin,
                totpEnabled = false,
                stepUpValid = false,
                stepUpExpiresAt = (DateTimeOffset?)null,
            });
        var user = await CurrentUserAsync(context, identity, ct);
        return user is null
            ? Results.Unauthorized()
            : Results.Ok(UserView(user, identity, context.User, "cookie"));
    });

    private static Task<IResult> ListUsersAsync(
        ControllerIdentityService identity,
        CancellationToken ct) => GuardAsync(async () =>
        Results.Ok((await identity.ListUsersAsync(ct)).Select(UserView)));

    private static Task<IResult> CreateUserAsync(
        CreateUserRequest? body,
        HttpContext context,
        ControllerIdentityService identity,
        CancellationToken ct) => GuardAsync(async () =>
    {
        if (body is null)
            return Results.BadRequest(new { error = "A request body is required" });
        var user = await identity.CreateUserAsync(
            context.User, body.Username, body.Password, body.Role, ct);
        return Results.Created($"/api/auth/users/{user.Id}", UserView(user));
    });

    private static Task<IResult> UpdateUserAsync(
        int id,
        UpdateUserRequest? body,
        ControllerIdentityService identity,
        CancellationToken ct) => GuardAsync(async () =>
    {
        if (body is null)
            return Results.BadRequest(new { error = "A request body is required" });
        return Results.Ok(UserView(await identity.UpdateUserAsync(
            id, body.Role, body.Password, body.Disabled, ct)));
    });

    private static Task<IResult> ResetTotpAsync(
        int id,
        ControllerIdentityService identity,
        CancellationToken ct) => GuardAsync(async () =>
    {
        await identity.ResetTotpAsync(id, ct);
        return Results.NoContent();
    });

    private static Task<IResult> EnrollTotpAsync(
        HttpContext context,
        ControllerIdentityService identity,
        CancellationToken ct) => GuardAsync(async () =>
    {
        var id = ControllerIdentityService.UserId(context.User);
        if (id is null)
            return Results.Forbid();
        var enrollment = await identity.BeginTotpEnrollmentAsync(id.Value, ct);
        return Results.Ok(new { secret = enrollment.Secret, otpauthUri = enrollment.Uri });
    });

    private static Task<IResult> ConfirmTotpAsync(
        TotpRequest? body,
        HttpContext context,
        ControllerIdentityService identity,
        ControllerLoginThrottle throttle,
        CancellationToken ct) => GuardAsync(async () =>
    {
        var id = ControllerIdentityService.UserId(context.User);
        if (id is null)
            return Results.Forbid();
        var key = ThrottleKey("totp-confirm", id.Value.ToString(), context);
        if (Throttled(throttle.RetryAfter(key)) is { } throttled)
            return throttled;
        if (!await identity.ConfirmTotpAsync(id.Value, body?.Code, ct))
            return InvalidCode(throttle.RecordFailure(key));

        throttle.Reset(key);
        var user = await identity.FindUserAsync(id.Value, ct);
        await SignInAsync(context, identity, user!);
        return Results.Ok(new { totpEnabled = true });
    });

    private static Task<IResult> StepUpAsync(
        TotpRequest? body,
        HttpContext context,
        ControllerIdentityService identity,
        ControllerLoginThrottle throttle,
        TimeProvider time,
        CancellationToken ct) => GuardAsync(async () =>
    {
        var id = ControllerIdentityService.UserId(context.User);
        if (id is null)
            return Results.Forbid();
        var key = ThrottleKey("totp-step-up", id.Value.ToString(), context);
        if (Throttled(throttle.RetryAfter(key)) is { } throttled)
            return throttled;
        if (!await identity.VerifyStepUpAsync(id.Value, body?.Code, ct))
            return InvalidCode(throttle.RecordFailure(key));

        throttle.Reset(key);
        var user = await identity.FindUserAsync(id.Value, ct);
        var steppedUpAt = time.GetUtcNow();
        await SignInAsync(context, identity, user!, steppedUpAt);
        return Results.Ok(new
        {
            stepUpValid = true,
            stepUpExpiresAt = steppedUpAt + ControllerIdentityDefaults.StepUpLifetime,
        });
    });

    private static Task SignInAsync(
        HttpContext context,
        ControllerIdentityService identity,
        ControllerUser user,
        DateTimeOffset? steppedUpAt = null) => context.SignInAsync(
            ControllerIdentityDefaults.AuthenticationScheme,
            identity.CreatePrincipal(user, steppedUpAt),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = false });

    private static Task<ControllerUser?> CurrentUserAsync(
        HttpContext context, ControllerIdentityService identity, CancellationToken ct)
    {
        var id = ControllerIdentityService.UserId(context.User);
        return id is null ? Task.FromResult<ControllerUser?>(null) : identity.FindUserAsync(id.Value, ct);
    }

    private static object UserView(ControllerUser user) => new
    {
        user.Id,
        user.Username,
        user.Role,
        user.TotpEnabled,
        user.CreatedAt,
        user.LastLoginAt,
        user.DisabledAt,
    };

    private static object UserView(
        ControllerUser user, ControllerIdentityService identity, ClaimsPrincipal principal, string authentication) => new
        {
            authentication,
            user.Id,
            user.Username,
            user.Role,
            user.TotpEnabled,
            stepUpValid = identity.HasFreshStepUp(principal),
            stepUpExpiresAt = identity.StepUpExpiresAt(principal),
        };

    private static string ThrottleKey(string operation, string? identifier, HttpContext context)
    {
        var normalized = identifier?.Trim().ToLowerInvariant() ?? "";
        return $"{operation}:{normalized[..Math.Min(normalized.Length, 256)]}:{context.Connection.RemoteIpAddress}";
    }

    private static IResult InvalidCode(TimeSpan? retry) => Throttled(retry) ?? Results.Json(
        new { error = "Invalid or expired verification code" }, statusCode: StatusCodes.Status401Unauthorized);

    private static IResult? Throttled(TimeSpan? retryAfter) => retryAfter is null
        ? null
        : Results.Json(new
        {
            error = "Too many attempts; try again later",
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.Value.TotalSeconds)),
        }, statusCode: StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> GuardAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ControllerIdentityException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
    }
}
