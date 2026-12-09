using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services.SshCredentials;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Tests;

public sealed class DeviceSshConnectionsTests : IDisposable
{
    private readonly TemporarySecretProtector _secrets = new();
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly OpenInformDbContext _db;
    private readonly Device _device;

    public DeviceSshConnectionsTests()
    {
        _connection.Open();
        _db = new OpenInformDbContext(
            new DbContextOptionsBuilder<OpenInformDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        var site = new Site { Name = "Credential test" };
        _db.Sites.Add(site);
        _db.SaveChanges();
        _device = new Device
        {
            SiteId = site.Id,
            MAC = "AABBCCDDEEFF",
            IpAddress = "192.0.2.20",
        };
        _db.Devices.Add(_device);
        _db.SaveChanges();
    }

    [Fact]
    public async Task ConnectionOptionsUseOnlyDeviceHostPortAndStoredPin()
    {
        var generated = SshKeyPairGenerator.Generate();
        var fingerprint = SshHostKeyFingerprint.FromPublicKey("test-host-key"u8.ToArray());
        _db.DeviceSshCredentials.Add(new DeviceSshCredential
        {
            DeviceId = _device.Id,
            Username = "admin",
            ProtectedPrivateKey = _secrets.Protector.Protect(generated.PrivateKeyOpenSsh),
            PublicKey = generated.PublicKeyOpenSsh,
            HostKeyAlgorithm = "ssh-ed25519",
            HostKeySha256Fingerprint = fingerprint.Value,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        var factory = new FakeTransportFactory();
        var connections = new DeviceSshConnections(_db, _secrets.Protector, factory);

        var options = await connections.GetConnectionOptionsAsync(_device.Id, CancellationToken.None);
        await using var transport = await connections.ConnectAsync(_device.Id, CancellationToken.None);

        Assert.Equal("192.0.2.20", options.Host);
        Assert.Equal(22, options.Port);
        Assert.Equal(generated.PrivateKeyOpenSsh, options.PrivateKeyPem);
        Assert.Equal(fingerprint, options.HostKeyFingerprint);
        Assert.Equal(options.Host, factory.LastOptions!.Host);
        Assert.Equal(options.Port, factory.LastOptions.Port);
        Assert.Equal(options.PrivateKeyPem, factory.LastOptions.PrivateKeyPem);
        Assert.Equal(options.HostKeyFingerprint, factory.LastOptions.HostKeyFingerprint);
        var stored = await _db.DeviceSshCredentials.AsNoTracking().SingleAsync(CancellationToken.None);
        Assert.NotNull(stored.LastUsedAt);
    }

    [Fact]
    public async Task RevokedCredentialsCannotResolveOrConnect()
    {
        var generated = SshKeyPairGenerator.Generate();
        _db.DeviceSshCredentials.Add(new DeviceSshCredential
        {
            DeviceId = _device.Id,
            Username = "admin",
            ProtectedPrivateKey = _secrets.Protector.Protect(generated.PrivateKeyOpenSsh),
            PublicKey = generated.PublicKeyOpenSsh,
            HostKeyAlgorithm = "ssh-ed25519",
            HostKeySha256Fingerprint = SshHostKeyFingerprint.FromPublicKey("test-host-key"u8.ToArray()).Value,
            RevokedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        var connections = new DeviceSshConnections(_db, _secrets.Protector);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            connections.GetConnectionOptionsAsync(_device.Id, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            connections.ConnectAsync(_device.Id, CancellationToken.None));
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        _secrets.Dispose();
    }

    private sealed class FakeTransportFactory : ISshTransportFactory
    {
        public SshTransportOptions? LastOptions { get; private set; }

        public ISshTransport Create(SshTransportOptions options)
        {
            LastOptions = options;
            return new FakeTransport();
        }
    }

    private sealed class FakeTransport : ISshTransport
    {
        public Task<SshCommandResult> ExecuteAsync(string command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ISshShellSession> OpenShellAsync(
            SshTerminalDimensions dimensions,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
