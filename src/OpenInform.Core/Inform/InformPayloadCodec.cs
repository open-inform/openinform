using System.Text.Json;

namespace OpenInform.Core.Inform;

/// <summary>
/// Wires the inform payload-processing pipeline:
/// decrypt, then decompress, then JSON-parse. Transport-agnostic.
/// </summary>
public static class InformPayloadCodec
{
    /// <summary>
    /// Decodes an incoming inform envelope to its JSON payload.
    /// </summary>
    /// <param name="envelope">The parsed envelope.</param>
    /// <param name="key">The 16-byte authkey selected for this device.</param>
    /// <param name="allowPlaintext">
    /// Whether unencrypted informs are accepted (global config in the real
    /// controller; real devices always encrypt).
    /// </param>
    /// <param name="aesGcmOnly">Per-device GCM-only enforcement bit.</param>
    /// <param name="zlib">Zlib codec; defaults to <see cref="ZlibInformCompression"/>.</param>
    /// <param name="snappy">Snappy codec; defaults to <see cref="SnappyInformCompression"/>.</param>
    /// <returns>The decoded JSON payload, and whether the default authkey was used.</returns>
    public static byte[] Decode(
        InformEnvelope envelope,
        byte[] key,
        bool allowPlaintext = false,
        bool aesGcmOnly = false,
        IInformCompression? zlib = null,
        IInformCompression? snappy = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        byte[] data;
        bool defaultAuthKeyUsed = key.AsSpan().SequenceEqual(InformCrypto.DefaultKeyBytes);
        if (envelope.IsEncrypted)
        {
            data = InformCrypto.DecryptPayload(envelope, key, aesGcmOnly);
        }
        else
        {
            if (!allowPlaintext)
                throw new InformProtocolException("Unencrypted payload is not allowed");

            data = envelope.Payload;
        }

        if (envelope.IsZlibCompressed && envelope.IsSnappyCompressed)
            throw new InformProtocolException("Both zlib and snappy compression flags set");

        if (envelope.IsZlibCompressed)
            data = (zlib ?? new ZlibInformCompression()).Decompress(data, defaultAuthKeyUsed);
        else if (envelope.IsSnappyCompressed)
            data = (snappy ?? new SnappyInformCompression()).Decompress(data, defaultAuthKeyUsed);

        return data;
    }

    /// <summary>Validates that the decoded payload is JSON ("invalid JSON" -> 400).</summary>
    public static JsonDocument ParseJson(byte[] data)
    {
        try
        {
            return JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            throw new InformProtocolException("invalid JSON");
        }
    }
}
