using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

public sealed class UplinkRequestAuthenticator(
    IOptions<UplinkOptions> options,
    TimeProvider timeProvider)
{
    public const string TimestampHeader = "X-OpenInform-Timestamp";
    public const string DeliveryIdHeader = "X-OpenInform-Delivery-Id";
    public const string SignatureHeader = "X-OpenInform-Signature";

    public UplinkResult Authenticate(HttpContext context, byte[] body, out string deliveryId)
    {
        deliveryId = context.Request.Headers[DeliveryIdHeader].ToString();
        var timestamp = context.Request.Headers[TimestampHeader].ToString();
        var signature = context.Request.Headers[SignatureHeader].ToString();

        byte[] secret;
        try
        {
            secret = Convert.FromBase64String(options.Value.HmacSecret ?? "");
        }
        catch (FormatException)
        {
            secret = [];
        }
        if (secret.Length < 32)
            return new UplinkResult(StatusCodes.Status503ServiceUnavailable, "Uplink event authentication is not configured");

        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var unixSeconds)
            || !signature.StartsWith("sha256=", StringComparison.Ordinal)
            || signature.Length != 71)
        {
            return new UplinkResult(StatusCodes.Status401Unauthorized, "Invalid uplink event authentication");
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var window = Math.Clamp(options.Value.ReplayWindowSeconds, 30, 3600);
        if (Math.Abs(now - unixSeconds) > window)
            return new UplinkResult(StatusCodes.Status401Unauthorized, "Invalid uplink event authentication");

        byte[] supplied;
        try
        {
            supplied = Convert.FromHexString(signature.AsSpan(7));
        }
        catch (FormatException)
        {
            return new UplinkResult(StatusCodes.Status401Unauthorized, "Invalid uplink event authentication");
        }

        var signed = Combine(Encoding.UTF8.GetBytes($"{timestamp}\n{deliveryId}\n"), body);
        var expected = HMACSHA256.HashData(secret, signed);
        return CryptographicOperations.FixedTimeEquals(expected, supplied)
            ? new UplinkResult(StatusCodes.Status200OK)
            : new UplinkResult(StatusCodes.Status401Unauthorized, "Invalid uplink event authentication");
    }

    private static byte[] Combine(byte[] prefix, byte[] body)
    {
        var result = new byte[prefix.Length + body.Length];
        Buffer.BlockCopy(prefix, 0, result, 0, prefix.Length);
        Buffer.BlockCopy(body, 0, result, prefix.Length, body.Length);
        return result;
    }
}
