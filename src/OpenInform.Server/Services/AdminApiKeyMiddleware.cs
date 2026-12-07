using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

/// <summary>Requires an administrator bearer token for every /api endpoint.</summary>
public sealed class AdminApiKeyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IOptions<AdminOptions> options)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        var expected = options.Value.ApiKey;
        if (string.IsNullOrWhiteSpace(expected))
        {
            context.Response.Headers["X-OpenInform-Admin-Auth"] = "not-configured";
            await RejectAsync(context, StatusCodes.Status503ServiceUnavailable,
                "Admin API is disabled until Admin:ApiKey is configured");
            return;
        }

        var authorization = context.Request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        if (!authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
            || !FixedTimeEquals(expected, authorization[scheme.Length..]))
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await RejectAsync(context, StatusCodes.Status401Unauthorized,
                "A valid admin bearer token is required");
            return;
        }

        await next(context);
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
