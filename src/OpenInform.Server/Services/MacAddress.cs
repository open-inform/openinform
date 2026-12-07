namespace OpenInform.Server.Services;

/// <summary>
/// MAC normalization to the storage format: 12 lowercase hex characters, no
/// separators (see <see cref="OpenInform.Data.Entities.Device.MAC"/>).
/// </summary>
public static class MacAddress
{
    /// <summary>Accepts hex with optional ':', '-' or '.' separators.</summary>
    public static bool TryNormalize(string? input, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(input))
            return false;

        Span<char> buffer = stackalloc char[12];
        var i = 0;
        foreach (var c in input)
        {
            if (c is ':' or '-' or '.')
                continue;
            if (i >= buffer.Length || !Uri.IsHexDigit(c))
                return false;
            buffer[i++] = char.ToLowerInvariant(c);
        }

        if (i != buffer.Length)
            return false;

        normalized = new string(buffer);
        return true;
    }

    /// <summary>Normalizes the 6 raw bytes of an inform header hwaddr field.</summary>
    public static string FromBytes(byte[] hwAddr) => Convert.ToHexString(hwAddr).ToLowerInvariant();
}
