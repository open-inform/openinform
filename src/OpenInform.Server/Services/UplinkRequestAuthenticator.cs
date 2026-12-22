using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Data;
using OpenInform.Server.Configuration;
using OpenInform.Server.Security;

namespace OpenInform.Server.Services;

public sealed record UplinkAuthentication(Guid BoxId, string KeyId, string DeliveryId);

public sealed class UplinkRequestAuthenticator(
    OpenInformDbContext db,
    ISecretProtector protector,
    IOptions<UplinkOptions> options,
    TimeProvider timeProvider)
{
    public const string TimestampHeader = "X-OpenInform-Timestamp";
    public const string DeliveryIdHeader = "X-OpenInform-Delivery-Id";
    public const string KeyIdHeader = "X-OpenInform-Key-Id";
    public const string SignatureHeader = "X-OpenInform-Signature";

    public async Task<(UplinkResult Result, UplinkAuthentication? Authentication)> AuthenticateAsync(
        HttpContext context,
        byte[] body)
    {
        var deliveryId = context.Request.Headers[DeliveryIdHeader].ToString();
        var timestamp = context.Request.Headers[TimestampHeader].ToString();
        var keyId = context.Request.Headers[KeyIdHeader].ToString();
        var signature = context.Request.Headers[SignatureHeader].ToString();
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var unixSeconds)
            || keyId.Length is 0 or > 64
            || !signature.StartsWith("sha256=", StringComparison.Ordinal)
            || signature.Length != 71
            || signature[7..].Any(c => c is >= 'A' and <= 'F')
            || !TryReadBoxId(body, out var boxIdText, out var boxId))
        {
            return (Unauthorized(), null);
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var window = Math.Clamp(options.Value.ReplayWindowSeconds, 30, 3600);
        if (Math.Abs(now - unixSeconds) > window)
            return (Unauthorized(), null);

        var key = await db.UplinkBoxKeys.Include(k => k.Box).SingleOrDefaultAsync(
            k => k.BoxId == boxId && k.KeyId == keyId);
        if (key?.Box is null || key.Box.DisabledAt is not null
            || key.State is not (UplinkBoxService.Active or UplinkBoxService.Retiring))
        {
            return (Unauthorized(), null);
        }

        byte[] secret;
        try
        {
            secret = Convert.FromBase64String(protector.Unprotect(key.ProtectedSecret));
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return (new UplinkResult(StatusCodes.Status503ServiceUnavailable,
                "Uplink key storage is unavailable"), null);
        }
        if (secret.Length < 32)
            return (new UplinkResult(StatusCodes.Status503ServiceUnavailable,
                "Uplink key storage is unavailable"), null);

        byte[] supplied;
        try
        {
            supplied = Convert.FromHexString(signature.AsSpan(7));
        }
        catch (FormatException)
        {
            return (Unauthorized(), null);
        }

        var prefix = Encoding.UTF8.GetBytes($"v2\n{timestamp}\n{boxIdText}\n{keyId}\n{deliveryId}\n");
        var signed = Combine(prefix, body);
        var expected = HMACSHA256.HashData(secret, signed);
        return CryptographicOperations.FixedTimeEquals(expected, supplied)
            ? (new UplinkResult(StatusCodes.Status200OK), new UplinkAuthentication(boxId, keyId, deliveryId))
            : (Unauthorized(), null);
    }

    private static bool TryReadBoxId(byte[] body, out string boxIdText, out Guid boxId)
    {
        boxIdText = "";
        boxId = Guid.Empty;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("box_id", out var property)
                || property.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            boxIdText = property.GetString() ?? "";
            return Guid.TryParseExact(boxIdText, "D", out boxId);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static UplinkResult Unauthorized() =>
        new(StatusCodes.Status401Unauthorized, "Invalid uplink event authentication");

    private static byte[] Combine(byte[] prefix, byte[] body)
    {
        var result = new byte[prefix.Length + body.Length];
        Buffer.BlockCopy(prefix, 0, result, 0, prefix.Length);
        Buffer.BlockCopy(body, 0, result, prefix.Length, body.Length);
        return result;
    }
}
