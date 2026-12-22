using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;
using OpenInform.Server.Security;

namespace OpenInform.Server.Services.Identity;

public static class ControllerIdentityExtensions
{
    public static IServiceCollection AddControllerIdentity(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ControllerLoginThrottle>();
        services.AddSingleton<IAuthorizationHandler, ControllerStepUpAuthorizationHandler>();
        services.AddScoped<ControllerTotpService>();
        services.AddScoped<ControllerIdentityService>();

        services.AddAuthentication(ControllerIdentityDefaults.AuthenticationScheme)
            .AddCookie(ControllerIdentityDefaults.AuthenticationScheme, options =>
            {
                options.Cookie.Name = ControllerIdentityDefaults.CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.IsEssential = true;
                options.ExpireTimeSpan = ControllerIdentityDefaults.SessionLifetime;
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
                options.Events.OnValidatePrincipal = ValidatePrincipalAsync;
            });

        services.AddOptions<CookieAuthenticationOptions>(ControllerIdentityDefaults.AuthenticationScheme)
            .Configure<IOptions<AdminOptions>>((options, admin) =>
            {
                if (admin.Value.AllowInsecureCookies)
                    options.Cookie.SecurePolicy = CookieSecurePolicy.None;
            });

        services.AddAuthorization(options =>
        {
            options.AddPolicy(ControllerIdentityPolicies.Viewer, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(ControllerUserRoles.Viewer, ControllerUserRoles.Operator,
                    ControllerUserRoles.SecurityAdmin));
            options.AddPolicy(ControllerIdentityPolicies.Operator, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(ControllerUserRoles.Operator, ControllerUserRoles.SecurityAdmin));
            options.AddPolicy(ControllerIdentityPolicies.SecurityAdmin, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(ControllerUserRoles.SecurityAdmin)
                .RequireAssertion(context =>
                    context.User.Identity?.AuthenticationType == ControllerIdentityDefaults.AuthenticationScheme
                    && ControllerIdentityService.UserId(context.User) is not null));
            options.AddPolicy(ControllerIdentityPolicies.SecurityAdminStepUp, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(ControllerUserRoles.SecurityAdmin)
                .RequireClaim(ControllerIdentityClaimTypes.TotpEnabled, "true")
                .AddRequirements(new ControllerStepUpRequirement()));
        });
        return services;
    }

    /// <summary>Replaces the legacy admin-key middleware registration; authentication precedes authorization.</summary>
    public static IApplicationBuilder UseControllerIdentity(this IApplicationBuilder app)
    {
        app.UseAuthentication();
        app.Use(RequireSameOriginForCookieWrites);
        app.UseMiddleware<AdminApiKeyMiddleware>();
        app.UseAuthorization();
        return app;
    }

    private static async Task RequireSameOriginForCookieWrites(HttpContext context, RequestDelegate next)
    {
        var isCookie = context.User.Identity?.AuthenticationType == ControllerIdentityDefaults.AuthenticationScheme
                       && context.User.Identity.IsAuthenticated;
        var isWrite = !HttpMethods.IsGet(context.Request.Method)
                      && !HttpMethods.IsHead(context.Request.Method)
                      && !HttpMethods.IsOptions(context.Request.Method)
                      && !HttpMethods.IsTrace(context.Request.Method);
        if (isCookie && isWrite)
        {
            var crossSite = string.Equals(context.Request.Headers["Sec-Fetch-Site"], "cross-site", StringComparison.OrdinalIgnoreCase);
            var origin = context.Request.Headers.Origin.ToString();
            var wrongOrigin = origin.Length > 0
                              && (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                                  || !string.Equals(uri.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase)
                                  || !string.Equals(uri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase));
            if (crossSite || wrongOrigin)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.Headers.CacheControl = "no-store";
                await context.Response.WriteAsJsonAsync(new { error = "Cross-origin request rejected" });
                return;
            }
        }
        await next(context);
    }

    private static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var id = principal is null ? null : ControllerIdentityService.UserId(principal);
        if (principal is null || id is null)
        {
            context.RejectPrincipal();
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<OpenInformDbContext>();
        var user = await db.ControllerUsers.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == id.Value, context.HttpContext.RequestAborted);
        var valid = user is not null && user.DisabledAt is null
                    && principal.FindFirstValue(ClaimTypes.Role) == user.Role
                    && principal.FindFirstValue(ClaimTypes.Name) == user.Username
                    && principal.FindFirstValue(ControllerIdentityClaimTypes.SecurityStamp)
                    == ControllerIdentityService.SecurityStamp(user)
                    && principal.FindFirstValue(ControllerIdentityClaimTypes.TotpEnabled)
                    == (user.TotpEnabled ? "true" : "false");
        if (valid)
            return;

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(ControllerIdentityDefaults.AuthenticationScheme);
    }
}
