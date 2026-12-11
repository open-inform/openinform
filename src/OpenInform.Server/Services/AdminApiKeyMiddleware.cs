using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;
using OpenInform.Server.Security;

namespace OpenInform.Server.Services;

/// <summary>Authenticates legacy API automation without treating it as an interactive user.</summary>
public sealed class AdminApiKeyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IOptions<AdminOptions> options)
    {
        if (!context.Request.Path.StartsWithSegments("/api")
            || context.Request.Path.Equals("/api/uplink-events"))
        {
            await next(context);
            return;
        }

        if (context.User.Identity?.AuthenticationType == ControllerIdentityDefaults.AuthenticationScheme
            && context.User.Identity.IsAuthenticated)
        {
            await next(context);
            return;
        }

        var expected = options.Value.ApiKey;
        var supplied = SuppliedCredentials(context.Request);
        if (supplied.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(expected))
            {
                context.Response.Headers["X-OpenInform-Admin-Auth"] = "not-configured";
                await RejectAsync(context, StatusCodes.Status503ServiceUnavailable,
                    "Admin API is disabled until Admin:ApiKey is configured");
                return;
            }
            if (!supplied.Any(candidate => FixedTimeEquals(expected, candidate)))
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await RejectAsync(context, StatusCodes.Status401Unauthorized,
                    "A valid admin bearer token is required");
                return;
            }

            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, "legacy-api-key"),
                    new Claim(ClaimTypes.Role, ControllerUserRoles.SecurityAdmin),
                    new Claim(ControllerIdentityClaimTypes.LegacyApiKey, "true"),
                ], ControllerIdentityDefaults.LegacyApiKeyAuthentication));
            await next(context);
            return;
        }

        if (string.IsNullOrWhiteSpace(expected))
        {
            context.Response.Headers["X-OpenInform-Admin-Auth"] = "not-configured";
            await RejectAsync(context, StatusCodes.Status503ServiceUnavailable,
                "Admin API is disabled until Admin:ApiKey is configured");
            return;
        }

        if (context.Request.Path.StartsWithSegments("/api/auth"))
        {
            await next(context);
            return;
        }

        context.Response.Headers.WWWAuthenticate = "Bearer";
        await RejectAsync(context, StatusCodes.Status401Unauthorized,
            "A valid admin bearer token or controller session is required");
    }

    private static List<string> SuppliedCredentials(HttpRequest request)
    {
        var credentials = new List<string>();
        var authorization = request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        if (authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            credentials.Add(authorization[scheme.Length..]);
        var apiKey = request.Headers["X-Api-Key"].ToString();
        if (!string.IsNullOrEmpty(apiKey))
            credentials.Add(apiKey);
        return credentials;
    }

    private static bool FixedTimeEquals(string expected, string supplied)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }

    private static async Task RejectAsync(HttpContext context, int statusCode, string error)
    {
        context.Response.StatusCode = statusCode;
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsJsonAsync(new { error });
    }
}
