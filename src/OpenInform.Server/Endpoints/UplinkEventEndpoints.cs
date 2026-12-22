using OpenInform.Server.Services;

namespace OpenInform.Server.Endpoints;

public static class UplinkEventEndpoints
{
    private const int MaxBodyBytes = 16 * 1024;

    public static void MapUplinkEventEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/uplink-events", ReceiveAsync).AllowAnonymous();
    }

    private static async Task<IResult> ReceiveAsync(
        HttpContext context,
        UplinkRequestAuthenticator authenticator,
        UplinkService uplinks,
        CancellationToken ct)
    {
        if (context.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true)
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaxBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var body = await ReadBodyAsync(context.Request.Body, ct);
        if (body is null)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var (auth, authentication) = await authenticator.AuthenticateAsync(context, body);
        if (auth.StatusCode != StatusCodes.Status200OK || authentication is null)
            return Error(auth);

        var result = await uplinks.ProcessEventAsync(authentication, body, ct);
        return result.Error is not null
            ? Error(result)
            : Results.Json(new { accepted = true, duplicate = result.Duplicate }, statusCode: result.StatusCode);
    }

    private static async Task<byte[]?> ReadBodyAsync(Stream input, CancellationToken ct)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct);
            if (read == 0)
                return output.ToArray();
            if (output.Length + read > MaxBodyBytes)
                return null;
            output.Write(buffer, 0, read);
        }
    }

    private static IResult Error(UplinkResult result) =>
        Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
}
