using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenInform.Core.Inform;

namespace OpenInform.Server.Tests;

/// <summary>
/// Builds and decrypts inform envelopes with OpenInform.Core itself, exactly as
/// a device would (docs/protocol/03-inform-envelope.md, 04-encryption.md).
/// </summary>
public static class InformFixtures
{
    public const string InformContentType = "application/x-binary";

    /// <summary>Creates a fully encrypted inform message ready to POST.</summary>
    public static byte[] BuildInform(
        string macHex,
        string json,
        string authKey = InformCrypto.DefaultAuthKey,
        InformFlags flags = InformFlags.Encrypted)
    {
        var key = InformCrypto.ParseAuthKey(authKey);
        var envelope = new InformEnvelope
        {
            HwAddr = Convert.FromHexString(macHex),
            Iv = RandomNumberGenerator.GetBytes(InformEnvelope.IvLength),
            Flags = flags,
        };

        var plaintext = Encoding.UTF8.GetBytes(json);
        if (envelope.IsGcm)
        {
            // datalen must cover ciphertext + tag before the header is used as AAD.
            envelope.Payload = new byte[plaintext.Length + InformCrypto.GcmTagLength];
            envelope.Payload = InformCrypto.EncryptGcm(key, envelope.Iv, envelope.SerializeHeader(), plaintext);
        }
        else
        {
            envelope.Payload = InformCrypto.EncryptCbc(key, envelope.Iv, plaintext);
        }

        return envelope.Serialize();
    }

    public static ByteArrayContent InformContent(byte[] message)
    {
        var content = new ByteArrayContent(message);
        content.Headers.ContentType = new MediaTypeHeaderValue(InformContentType);
        return content;
    }

    /// <summary>Decrypts an inform response envelope back to its JSON document.</summary>
    public static async Task<JsonDocument> DecryptResponseAsync(HttpResponseMessage response, string authKey)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var envelope = InformEnvelope.Parse(bytes);
        var plaintext = InformCrypto.DecryptPayload(envelope, InformCrypto.ParseAuthKey(authKey));
        return JsonDocument.Parse(plaintext);
    }

    /// <summary>mgmc_cfg is a newline-separated list of key=value pairs.</summary>
    public static Dictionary<string, string> ParseMgmtCfg(string mgmtCfg)
    {
        return mgmtCfg
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.TrimEnd('\r').Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts.Length > 1 ? parts[1] : "");
    }
}
