using System.Text;
using OpenInform.Server.Ssh;
using Xunit;

namespace OpenInform.Server.Tests.Ssh;

public class SshHostKeyFingerprintTests
{
    private const string Sha256OfAbc = "SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0";

    [Fact]
    public void FromPublicKey_UsesOpenSshSha256Format()
    {
        var fingerprint = SshHostKeyFingerprint.FromPublicKey("abc"u8);

        Assert.Equal(Sha256OfAbc, fingerprint.Value);
        Assert.Equal(Sha256OfAbc, fingerprint.ToString());
        Assert.True(fingerprint.Matches("abc"u8));
        Assert.False(fingerprint.Matches("abd"u8));
        Assert.False(fingerprint.Matches(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Parse_AcceptsPaddedAndUnpaddedSha256()
    {
        var unpadded = SshHostKeyFingerprint.Parse(Sha256OfAbc);
        var padded = SshHostKeyFingerprint.Parse(Sha256OfAbc + "=");

        Assert.Equal(unpadded, padded);
        Assert.Equal(unpadded.GetHashCode(), padded.GetHashCode());
        Assert.True(unpadded.Matches(Encoding.ASCII.GetBytes("abc")));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("MD5:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0")]
    [InlineData("SHA1:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0")]
    [InlineData("sha256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0")]
    [InlineData("SHA256:short")]
    [InlineData("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa!")]
    [InlineData("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0==")]
    [InlineData("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0 ")]
    [InlineData("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Parse_RejectsNonSha256OrMalformedValues(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Assert.ThrowsAny<ArgumentException>(() => SshHostKeyFingerprint.Parse(value));
        }
        else
        {
            Assert.Throws<FormatException>(() => SshHostKeyFingerprint.Parse(value));
        }
    }

    [Fact]
    public void FromPublicKey_RejectsEmptyKey()
    {
        Assert.Throws<ArgumentException>(() => SshHostKeyFingerprint.FromPublicKey(ReadOnlySpan<byte>.Empty));
    }
}
