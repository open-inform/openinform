using System.Text;
using OpenInform.Server.Services.SshCredentials;
using Renci.SshNet;

namespace OpenInform.Server.Tests;

public sealed class SshKeyPairGeneratorTests
{
    [Fact]
    public void GeneratesUniqueEd25519KeysAcceptedBySshNet()
    {
        var first = SshKeyPairGenerator.Generate();
        var second = SshKeyPairGenerator.Generate();

        Assert.NotEqual(first.PrivateKeyOpenSsh, second.PrivateKeyOpenSsh);
        Assert.NotEqual(first.PublicKeyOpenSsh, second.PublicKeyOpenSsh);
        Assert.StartsWith("ssh-ed25519 ", first.PublicKeyOpenSsh, StringComparison.Ordinal);
        Assert.Contains("-----BEGIN OPENSSH PRIVATE KEY-----", first.PrivateKeyOpenSsh, StringComparison.Ordinal);
        Assert.DoesNotContain(first.PrivateKeyOpenSsh, first.PublicKeyOpenSsh, StringComparison.Ordinal);

        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(first.PrivateKeyOpenSsh), writable: false);
        using var parsed = new PrivateKeyFile(stream);
        Assert.NotNull(parsed);
    }
}
