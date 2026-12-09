using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using OpenInform.Server.Ssh;
using Renci.SshNet;
using Renci.SshNet.Common;
using SshConnectionInfo = Renci.SshNet.ConnectionInfo;

namespace OpenInform.Server.Services.SshCredentials;

public sealed class SshBootstrapClient : ISshBootstrapClient
{
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(20);

    public async Task<SshHostKeyObservation> ObserveHostKeyAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default)
    {
        ValidateEndpoint(host, port);
        SshHostKeyObservation? observation = null;
        using var timeout = CreateTimeout(cancellationToken);
        using var client = CreatePasswordClient(
            host,
            port,
            "openinform-observe",
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            publicKey =>
            {
                observation = new SshHostKeyObservation(
                    publicKey.Algorithm,
                    SshHostKeyFingerprint.FromPublicKey(publicKey.Key));
                return false;
            });

        try
        {
            await client.ConnectAsync(timeout.Token).WaitAsync(timeout.Token);
        }
        catch (SshException) when (observation is not null)
        {
            // Host-key observation intentionally rejects authentication.
        }
        finally
        {
            Disconnect(client);
        }

        return observation ?? throw new SshConnectionException(
            "The SSH handshake ended before a host key was received.");
    }

    public async Task<SshCommandResult> ExecuteAsync(
        SshBootstrapRequest request,
        string command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ValidateEndpoint(request.Host, request.Port);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Username);
        if (string.IsNullOrEmpty(request.Password))
        {
            throw new ArgumentException("A one-shot bootstrap password is required.", nameof(request));
        }

        ArgumentNullException.ThrowIfNull(request.HostKeyFingerprint);
        using var timeout = CreateTimeout(cancellationToken);
        using var client = CreatePasswordClient(
            request.Host,
            request.Port,
            request.Username,
            request.Password,
            publicKey => request.HostKeyFingerprint.Matches(publicKey.Key));
        try
        {
            await client.ConnectAsync(timeout.Token).WaitAsync(timeout.Token);
            using var remoteCommand = client.CreateCommand(command);
            remoteCommand.CommandTimeout = TimeSpan.FromSeconds(15);
            await remoteCommand.ExecuteAsync(timeout.Token);
            return new SshCommandResult(remoteCommand.ExitStatus, remoteCommand.Result, remoteCommand.Error);
        }
        finally
        {
            Disconnect(client);
        }
    }

    private static SshClient CreatePasswordClient(
        string host,
        int port,
        string username,
        string password,
        Func<(string Algorithm, byte[] Key), bool> verify)
    {
        var authentication = new PasswordAuthenticationMethod(username, password);
        var connection = new SshConnectionInfo(host, port, username, authentication)
        {
            Timeout = ConnectionTimeout,
            RetryAttempts = 0,
            Encoding = Encoding.UTF8,
        };
        var client = new SshClient(connection);
        client.HostKeyReceived += (_, args) =>
        {
            args.CanTrust = verify((args.HostKeyName, args.HostKey));
        };
        return client;
    }

    private static CancellationTokenSource CreateTimeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(OperationTimeout);
        return timeout;
    }

    private static void ValidateEndpoint(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host) || host != host.Trim() ||
            Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            throw new ArgumentException("Host must be a DNS name or IP address, not a URL.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }
    }

    private static void Disconnect(SshClient client)
    {
        if (!client.IsConnected)
        {
            return;
        }

        try
        {
            client.Disconnect();
        }
        catch (Exception exception) when (exception is SshException or SocketException or ObjectDisposedException)
        {
            // The one-shot operation has already completed or failed.
        }
    }
}
