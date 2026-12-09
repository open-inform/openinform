using OpenInform.Data.Entities;

namespace OpenInform.Server.Ssh;

/// <summary>Resolves a device-owned endpoint, credential, and host-key pin for internal callers.</summary>
public interface IDeviceSshConnections
{
    Task<ISshTransport> ConnectAsync(int deviceId, CancellationToken cancellationToken = default);

    Task<SshTransportOptions> GetConnectionOptionsAsync(int deviceId, CancellationToken cancellationToken = default);

    Task<DeviceSshCredential> GetRequiredCredentialAsync(int deviceId, CancellationToken cancellationToken = default);
}

public sealed record SshBootstrapRequest(
    string Host,
    int Port,
    string Username,
    string Password,
    SshHostKeyFingerprint HostKeyFingerprint);

public sealed record SshHostKeyObservation(string Algorithm, SshHostKeyFingerprint Fingerprint);

/// <summary>One-shot password access used only to install the first per-device public key.</summary>
public interface ISshBootstrapClient
{
    Task<SshHostKeyObservation> ObserveHostKeyAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default);

    Task<SshCommandResult> ExecuteAsync(
        SshBootstrapRequest request,
        string command,
        CancellationToken cancellationToken = default);
}
