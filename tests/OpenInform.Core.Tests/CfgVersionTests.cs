using OpenInform.Core.Config;

namespace OpenInform.Core.Tests;

/// <summary>
/// cfgversion is an opaque cookie: random 16-hex-char generation and plain
/// ordinal string comparison, no ordering or diffing (doc 06).
/// </summary>
public class CfgVersionTests
{
    [Fact]
    public void Generate_Produces16LowercaseHexChars()
    {
        string version = CfgVersion.Generate();

        Assert.Equal(16, version.Length);
        Assert.Equal(version, version.ToLowerInvariant());
        Assert.All(version, c => Assert.True(Uri.IsHexDigit(c), $"'{c}' is not hex"));
    }

    [Fact]
    public void Generate_IsRandomPerCall()
    {
        Assert.NotEqual(CfgVersion.Generate(), CfgVersion.Generate());
    }

    [Theory]
    [InlineData("0123456789abcdef", true)]
    [InlineData("ABCDEF0123456789", true)] // hex is hex; comparison is where case matters
    [InlineData("0123456789abcde", false)] // 15 chars
    [InlineData("0123456789abcdef0", false)] // 17 chars
    [InlineData("0123456789abcdeg", false)] // not hex
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValid_ChecksExactly16HexChars(string? value, bool expected)
    {
        Assert.Equal(expected, CfgVersion.IsValid(value));
    }

    [Fact]
    public void IsMatch_IdenticalStrings_Match()
    {
        Assert.True(CfgVersion.IsMatch("0123456789abcdef", "0123456789abcdef"));
    }

    [Fact]
    public void IsMatch_DifferentStrings_DoNotMatch()
    {
        Assert.False(CfgVersion.IsMatch("0123456789abcdef", "0123456789abcde0"));
    }

    [Fact]
    public void IsMatch_IsCaseSensitive_OrdinalComparison()
    {
        // The cookie is compared by ordinal equality; case difference = mismatch.
        Assert.False(CfgVersion.IsMatch("0123456789ABCDEF", "0123456789abcdef"));
    }

    [Fact]
    public void IsMatch_NullAgainstValue_DoesNotMatch()
    {
        Assert.False(CfgVersion.IsMatch(null, "0123456789abcdef"));
        Assert.False(CfgVersion.IsMatch("0123456789abcdef", null));
    }

    [Fact]
    public void IsMatch_NullAgainstNull_Matches()
    {
        // Device that never reported and controller expecting nothing: in sync.
        Assert.True(CfgVersion.IsMatch(null, null));
    }
}
