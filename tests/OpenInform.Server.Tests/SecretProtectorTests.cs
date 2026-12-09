using System.Security.Cryptography;
using OpenInform.Server.Security;

namespace OpenInform.Server.Tests;

internal sealed class TemporarySecretProtector : IDisposable
{
    public TemporarySecretProtector()
    {
        DirectoryPath = Path.Combine(Path.GetTempPath(), $"openinform-secret-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
        KeyPath = Path.Combine(DirectoryPath, "ssh-master.key");
        Protector = AesGcmSecretProtector.FromFile(KeyPath);
    }

    public string DirectoryPath { get; }

    public string KeyPath { get; }

    public AesGcmSecretProtector Protector { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}

public sealed class SecretProtectorTests
{
    [Fact]
    public void RoundTripUsesRandomNoncesAndStrictEnvelopes()
    {
        using var fixture = new TemporarySecretProtector();
        const string plaintext = "private-key-material\nwith-unicode-✓";

        var first = fixture.Protector.Protect(plaintext);
        var second = fixture.Protector.Protect(plaintext);

        Assert.NotEqual(first, second);
        Assert.Equal(plaintext, fixture.Protector.Unprotect(first));
        Assert.Equal(plaintext, fixture.Protector.Unprotect(second));
        Assert.Equal(5, first.Split('.').Length);
        Assert.StartsWith("v1.", first, StringComparison.Ordinal);
        Assert.ThrowsAny<CryptographicException>(() => fixture.Protector.Unprotect(first + "x"));
        Assert.ThrowsAny<CryptographicException>(() => fixture.Protector.Unprotect("v2.invalid"));
        Assert.ThrowsAny<CryptographicException>(() => fixture.Protector.Unprotect("v1.not-base64.not-base64.not-base64.not-base64"));
    }

    [Fact]
    public void TamperingAndWrongInstallationKeysFailClosed()
    {
        using var first = new TemporarySecretProtector();
        using var second = new TemporarySecretProtector();
        var protectedText = first.Protector.Protect("secret");
        var parts = protectedText.Split('.');
        var ciphertext = Convert.FromBase64String(parts[4]);
        ciphertext[0] ^= 1;
        parts[4] = Convert.ToBase64String(ciphertext);

        Assert.ThrowsAny<CryptographicException>(() => first.Protector.Unprotect(string.Join('.', parts)));
        Assert.ThrowsAny<CryptographicException>(() => second.Protector.Unprotect(protectedText));
    }

    [Fact]
    public void MasterKeyIsCreatedOwnerOnlyAndUnsafeExistingFileIsRejected()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new TemporarySecretProtector();
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(fixture.KeyPath));
        Assert.Equal(32, new FileInfo(fixture.KeyPath).Length);

        File.SetUnixFileMode(fixture.KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        Assert.Throws<InvalidOperationException>(() => AesGcmSecretProtector.FromFile(fixture.KeyPath));
    }

    [Fact]
    public void MissingConfigurationAndInvalidExistingKeyFailClosed()
    {
        Assert.Throws<InvalidOperationException>(() => AesGcmSecretProtector.FromFile(null));

        var directory = Path.Combine(Path.GetTempPath(), $"openinform-secret-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "invalid.key");
            File.WriteAllBytes(path, new byte[31]);
            Assert.Throws<InvalidOperationException>(() => AesGcmSecretProtector.FromFile(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task IncompleteMasterKeyWaitsForConcurrentWriter()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"openinform-secret-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "ssh-master.key");
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using var stream = new FileStream(path, options);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = Task.Run(() =>
            {
                started.SetResult();
                return AesGcmSecretProtector.FromFile(path);
            });
            await started.Task;
            SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromMilliseconds(250));
            Assert.False(pending.IsCompleted);

            var expected = RandomNumberGenerator.GetBytes(32);
            stream.Write(expected);
            stream.Flush(flushToDisk: true);
            stream.Dispose();

            var protector = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("secret", protector.Unprotect(protector.Protect("secret")));
            Assert.Equal(expected, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
