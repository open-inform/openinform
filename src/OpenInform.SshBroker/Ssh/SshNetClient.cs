using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using SshConnectionInfo = Renci.SshNet.ConnectionInfo;

[assembly: InternalsVisibleTo("OpenInform.Server.Tests")]

namespace OpenInform.Server.Ssh;

internal interface ISshClientFactory
{
    ISshClient Create(
        SshTransportOptions options,
        Func<ReadOnlyMemory<byte>, string, bool> hostKeyVerifier);
}

internal interface ISshClient : IDisposable
{
    bool IsConnected { get; }

    Task ConnectAsync(CancellationToken cancellationToken);

    void Disconnect();

    Task<SshCommandResult> ExecuteAsync(
        string command,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken);

    ISshShellStream OpenShell(SshTerminalDimensions dimensions);
}

internal interface ISshShellStream : IDisposable
{
    Stream Stream { get; }

    void Resize(SshTerminalDimensions dimensions);
}

internal sealed class SshNetClientFactory : ISshClientFactory
{
    public ISshClient Create(
        SshTransportOptions options,
        Func<ReadOnlyMemory<byte>, string, bool> hostKeyVerifier) =>
        new SshNetClient(CreateConnectionInfo(options), hostKeyVerifier);

    internal static SshConnectionInfo CreateConnectionInfo(SshTransportOptions options)
    {
        using var keyStream = new MemoryStream(
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetBytes(options.PrivateKeyPem),
            writable: false);
        var privateKey = new PrivateKeyFile(keyStream);
        var authentication = new PrivateKeyAuthenticationMethod(options.Username, privateKey);
        return new SshConnectionInfo(
            options.Host,
            options.Port,
            options.Username,
            authentication)
        {
            Timeout = options.ConnectionTimeout,
            Encoding = Encoding.UTF8,
            RetryAttempts = 0,
        };
    }
}

internal sealed class SshNetClient : ISshClient
{
    private readonly SshClient _client;
    private readonly Func<ReadOnlyMemory<byte>, string, bool> _hostKeyVerifier;

    internal SshNetClient(
        SshConnectionInfo connectionInfo,
        Func<ReadOnlyMemory<byte>, string, bool> hostKeyVerifier)
    {
        _hostKeyVerifier = hostKeyVerifier;
        _client = new SshClient(connectionInfo);
        _client.HostKeyReceived += OnHostKeyReceived;
    }

    public bool IsConnected => _client.IsConnected;

    public Task ConnectAsync(CancellationToken cancellationToken) =>
        _client.ConnectAsync(cancellationToken);

    public void Disconnect()
    {
        if (!_client.IsConnected)
        {
            return;
        }

        try
        {
            _client.Disconnect();
        }
        catch (Exception exception) when (exception is SshException or SocketException or ObjectDisposedException)
        {
            // Disconnect is also used during cancellation and best-effort cleanup.
        }
    }

    public async Task<SshCommandResult> ExecuteAsync(
        string commandText,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken)
    {
        using var command = _client.CreateCommand(commandText);
        command.CommandTimeout = commandTimeout;
        await command.ExecuteAsync(cancellationToken).ConfigureAwait(false);
        return new SshCommandResult(command.ExitStatus, command.Result, command.Error);
    }

    public ISshShellStream OpenShell(SshTerminalDimensions dimensions)
    {
        // This overload never requests agent, X11, or TCP forwarding.
        var stream = _client.CreateShellStream(
            terminalName: "xterm-256color",
            dimensions.Columns,
            dimensions.Rows,
            dimensions.WidthPixels,
            dimensions.HeightPixels,
            bufferSize: 16 * 1024,
            terminalModeValues: null);
        return new SshNetShellStream(stream);
    }

    public void Dispose()
    {
        _client.HostKeyReceived -= OnHostKeyReceived;
        Disconnect();
        _client.Dispose();
    }

    private void OnHostKeyReceived(object? sender, HostKeyEventArgs args)
    {
        args.CanTrust = _hostKeyVerifier(args.HostKey, args.HostKeyName);
    }
}

internal sealed class SshNetShellStream(ShellStream stream) : ISshShellStream
{
    public Stream Stream => stream;

    public void Resize(SshTerminalDimensions dimensions) =>
        stream.ChangeWindowSize(
            dimensions.Columns,
            dimensions.Rows,
            dimensions.WidthPixels,
            dimensions.HeightPixels);

    public void Dispose() => stream.Dispose();
}
