using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Services.SshCredentials;

internal interface ISshTransportFactory
{
    ISshTransport Create(SshTransportOptions options);
}

internal sealed class SshTransportFactory : ISshTransportFactory
{
    public ISshTransport Create(SshTransportOptions options) => new SshNetTransport(options);
}

public sealed class DeviceSshConnections : IDeviceSshConnections
{
    private readonly OpenInformDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly ISshTransportFactory _transportFactory;

    public DeviceSshConnections(OpenInformDbContext db, ISecretProtector protector)
        : this(db, protector, new SshTransportFactory())
    {
    }

    internal DeviceSshConnections(
        OpenInformDbContext db,
        ISecretProtector protector,
        ISshTransportFactory transportFactory)
    {
        _db = db;
        _protector = protector;
        _transportFactory = transportFactory;
    }

    public async Task<ISshTransport> ConnectAsync(int deviceId, CancellationToken cancellationToken = default)
    {
        var options = await GetConnectionOptionsAsync(deviceId, cancellationToken);
        var credential = await _db.DeviceSshCredentials.SingleAsync(
            item => item.DeviceId == deviceId && item.RevokedAt == null,
            cancellationToken);
        credential.LastUsedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        return _transportFactory.Create(options);
    }

    public async Task<SshTransportOptions> GetConnectionOptionsAsync(
        int deviceId,
        CancellationToken cancellationToken = default)
    {
        var credential = await GetRequiredCredentialAsync(deviceId, cancellationToken);
        if (!System.Net.IPAddress.TryParse(credential.Device!.IpAddress, out _))
        {
            throw new InvalidOperationException("The device has no valid management IP address.");
        }

        var privateKey = _protector.Unprotect(credential.ProtectedPrivateKey);
        return new SshTransportOptions
        {
            Host = credential.Device.IpAddress!,
            Port = 22,
            Username = credential.Username,
            PrivateKeyPem = privateKey,
            HostKeyAlgorithm = credential.HostKeyAlgorithm,
            HostKeyFingerprint = SshHostKeyFingerprint.Parse(credential.HostKeySha256Fingerprint),
            ConnectionTimeout = TimeSpan.FromSeconds(8),
            CommandTimeout = TimeSpan.FromSeconds(20),
            MaximumLifetime = TimeSpan.FromMinutes(15),
        };
    }

    public async Task<DeviceSshCredential> GetRequiredCredentialAsync(
        int deviceId,
        CancellationToken cancellationToken = default)
    {
        var credential = await _db.DeviceSshCredentials
            .Include(item => item.Device)
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.DeviceId == deviceId && item.RevokedAt == null,
                cancellationToken);
        return credential ?? throw new InvalidOperationException(
            "The device has no active SSH credential or has no management IP address.");
    }
}
