using System.Security.Cryptography;
using System.Text;

namespace OpenInform.Server.Services.Identity;

public sealed class ControllerTotpService(TimeProvider time)
{
    private const int PeriodSeconds = 30;
    private const int SecretSize = 20;
    private static readonly char[] Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".ToCharArray();

    public string GenerateSecret() => ToBase32(RandomNumberGenerator.GetBytes(SecretSize));

    public string EnrollmentUri(string issuer, string username, string secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(username)}" +
        $"?secret={secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period={PeriodSeconds}";

    public bool TryVerify(string secret, string? code, out long step)
    {
        step = 0;
        if (code is null || code.Length != 6 || code.Any(c => c is < '0' or > '9'))
            return false;

        byte[] key;
        try
        {
            key = FromBase32(secret);
        }
        catch (FormatException)
        {
            return false;
        }

        var currentStep = time.GetUtcNow().ToUnixTimeSeconds() / PeriodSeconds;
        for (var candidate = currentStep - 1; candidate <= currentStep + 1; candidate++)
        {
            if (CryptographicOperations.FixedTimeEquals(
                    ComputeCode(key, candidate), Encoding.ASCII.GetBytes(code)))
            {
                step = candidate;
                return true;
            }
        }
        return false;
    }

    internal static string ComputeCodeForTest(string secret, long step) =>
        Encoding.ASCII.GetString(ComputeCode(FromBase32(secret), step));

    private static byte[] ComputeCode(byte[] key, long step)
    {
        var counter = new byte[8];
        var value = step;
        for (var index = counter.Length - 1; index >= 0; index--)
        {
            counter[index] = (byte)value;
            value >>= 8;
        }
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24)
                     | (hash[offset + 1] << 16)
                     | (hash[offset + 2] << 8)
                     | hash[offset + 3];
        return Encoding.ASCII.GetBytes((binary % 1_000_000).ToString("D6"));
    }

    private static string ToBase32(byte[] bytes)
    {
        var result = new StringBuilder((bytes.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                result.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            result.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return result.ToString();
    }

    private static byte[] FromBase32(string value)
    {
        var output = new List<byte>(value.Length * 5 / 8);
        var buffer = 0;
        var bits = 0;
        foreach (var character in value)
        {
            var index = Array.IndexOf(Base32Alphabet, char.ToUpperInvariant(character));
            if (index < 0)
                throw new FormatException("Invalid Base32 value");
            buffer = (buffer << 5) | index;
            bits += 5;
            if (bits < 8)
                continue;
            output.Add((byte)(buffer >> (bits - 8)));
            bits -= 8;
        }
        return output.ToArray();
    }
}
