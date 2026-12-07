using System.Text.Json;
using Microsoft.Extensions.Options;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Server.Configuration;
using OpenInform.Server.Services;

namespace OpenInform.Server.Endpoints;

/// <summary>
/// The unauthenticated device-facing endpoints of
/// docs/protocol/08-http-api.md: POST /inform (the management
/// channel), GET /status (health JSON), GET /ident (controller UUID as
/// JSONP). /global-info deliberately stays unmapped (the real controller
/// answers 404 there).
/// </summary>
public static class DeviceEndpoints
{
    public static void MapDeviceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/inform", HandleInformAsync);
        app.MapGet("/status", HandleStatusAsync);
        app.MapGet("/ident", HandleIdent);
    }

    private static async Task<IResult> HandleInformAsync(
        HttpRequest request,
        InformService informService,
        ILogger<InformService> logger,
        CancellationToken ct)
    {
        InformResult result;
        try
        {
            var body = await ReadBodyAsync(request, ct);
            result = await informService.ProcessAsync(body, ct, LocalAuthority(request));
        }
        catch (InformProtocolException ex)
        {
            logger.LogWarning("Inform rejected with {Status}: {Message}", ex.HttpStatus, ex.Message);
            return Results.StatusCode(ex.HttpStatus);
        }
        catch (NotSupportedException ex)
        {
            // Snappy-compressed inform: Core's SnappyInformCompression is a
            // stub until the capture campaign shows whether real Snappy is
            // needed. Answer "controller busy" so the device backs off and
            // retries instead of erroring.
            logger.LogWarning(ex, "Snappy-compressed inform received but Snappy is not implemented; answering 503");
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        return result.Body is null
            ? Results.StatusCode(result.HttpStatus)
            : Results.Bytes(result.Body, result.ContentType);
    }

    private static string? LocalAuthority(HttpRequest request)
    {
        var connection = request.HttpContext.Connection;
        if (connection.LocalIpAddress is not { } ip)
            return null;
        var host = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{ip}]"
            : ip.ToString();
        return $"{host}:{connection.LocalPort}";
    }

    private static async Task<IResult> HandleStatusAsync(
        OpenInformDbContext db,
        IOptions<OpenInformOptions> options,
        CancellationToken ct)
    {
        var dbConnected = await db.Database.CanConnectAsync(ct);
        return Results.Json(new
        {
            server_running = true,
            db_running = dbConnected,
            db_connected = dbConnected,
            db_journaling = true,
            db_repairing = false,
            db_importing = false,
            uuid = options.Value.ControllerUuid,
            up = true,
            server_version = ServerInfo.Version,
        });
    }

    private static IResult HandleIdent(HttpRequest request, IOptions<OpenInformOptions> options)
    {
        // Answered as JSONP; the callback query parameter
        // overrides the function name, sanitized to a plain JS identifier path.
        var callback = request.Query["callback"].ToString();
        if (!IsValidJsonpCallback(callback))
            callback = "callback";

        var inner = JsonSerializer.Serialize(new { controller_uuid = options.Value.ControllerUuid });
        return Results.Text($"{callback}({inner});", "application/javascript");
    }

    private static bool IsValidJsonpCallback(string callback)
    {
        return callback.Length > 0
            && !char.IsDigit(callback[0])
            && callback.All(c => char.IsLetterOrDigit(c) || c is '_' or '$' or '.');
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is > InformEnvelope.MaxInformSize)
            throw new InformProtocolException("Content too long");

        using var ms = new MemoryStream();
        var scratch = new byte[8192];
        var remaining = (long)InformEnvelope.MaxInformSize + 1;
        int read;
        while (remaining > 0
            && (read = await request.Body.ReadAsync(scratch.AsMemory(0, (int)Math.Min(scratch.Length, remaining)), ct)) > 0)
        {
            ms.Write(scratch, 0, read);
            remaining -= read;
        }

        var body = ms.ToArray();
        if (body.Length > InformEnvelope.MaxInformSize)
            throw new InformProtocolException("Content too long");
        return body;
    }
}
