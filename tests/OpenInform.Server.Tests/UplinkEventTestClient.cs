using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

internal static class UplinkEventTestClient
{
    public static Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string json,
        string deliveryId,
        long? timestamp = null,
        string? signature = null,
        string secret = UplinkTestData.Secret,
        string keyId = UplinkTestData.KeyId,
        Guid? signatureBoxId = null,
        bool injectBoxId = true)
    {
        var document = JsonNode.Parse(json)!.AsObject();
        if (injectBoxId)
            document["box_id"] ??= UplinkTestData.BoxId.ToString();
        var body = Encoding.UTF8.GetBytes(document.ToJsonString());
        var timestampText = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        if (signature is null)
        {
            var bodyBoxText = document["box_id"]?.GetValue<string>() ?? "";
            var signedBoxText = signatureBoxId?.ToString() ?? bodyBoxText;
            var prefix = Encoding.UTF8.GetBytes(
                $"v2\n{timestampText}\n{signedBoxText}\n{keyId}\n{deliveryId}\n");
            var signed = new byte[prefix.Length + body.Length];
            Buffer.BlockCopy(prefix, 0, signed, 0, prefix.Length);
            Buffer.BlockCopy(body, 0, signed, prefix.Length, body.Length);
            signature = "sha256=" + Convert.ToHexString(
                HMACSHA256.HashData(Convert.FromBase64String(secret), signed)).ToLowerInvariant();
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/uplink-events");
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(UplinkRequestAuthenticator.TimestampHeader, timestampText);
        request.Headers.Add(UplinkRequestAuthenticator.DeliveryIdHeader, deliveryId);
        request.Headers.Add(UplinkRequestAuthenticator.KeyIdHeader, keyId);
        request.Headers.Add(UplinkRequestAuthenticator.SignatureHeader, signature);
        return client.SendAsync(request);
    }
}
