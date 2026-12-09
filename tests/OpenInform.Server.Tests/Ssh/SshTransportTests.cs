using System.Security.Cryptography;
using System.Text;
using OpenInform.Server.Ssh;
using Renci.SshNet.Common;
using Xunit;
using PrivateKeyAuthenticationMethod = Renci.SshNet.PrivateKeyAuthenticationMethod;

namespace OpenInform.Server.Tests.Ssh;

public class SshTransportTests
{
    private static readonly byte[] HostKey = "test-host-public-key"u8.ToArray();

    [Fact]
    public async Task ExecuteAsync_ReturnsCommandResultWithoutAnExternalServer()
    {
        var factory = new FakeSshClientFactory();
        factory.Client.OnExecute = (command, timeout, _) =>
        {
            Assert.Equal("cat /etc/version", command);
            Assert.Equal(TimeSpan.FromSeconds(5), timeout);
            return Task.FromResult(new SshCommandResult(0, "test-version\n", ""));
        };
        await using var transport = CreateTransport(factory, out _);

        var result = await transport.ExecuteAsync("cat /etc/version");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("test-version\n", result.StandardOutput);
        Assert.Equal("", result.StandardError);
        Assert.True(factory.Client.IsConnected);
    }

    [Fact]
    public async Task Connect_RejectsMismatchedHostKeyAndDisposesClient()
    {
        var factory = new FakeSshClientFactory();
        await using var transport = CreateTransport(
            factory,
            out _,
            ValidOptions(hostKeyFingerprint:
                SshHostKeyFingerprint.FromPublicKey("different-host-key"u8)));

        await Assert.ThrowsAsync<SshConnectionException>(() => transport.ExecuteAsync("true"));

        Assert.True(factory.Client.IsDisposed);
    }

    [Fact]
    public async Task Connect_RejectsMismatchedHostKeyAlgorithm()
    {
        var factory = new FakeSshClientFactory();
        await using var transport = CreateTransport(
            factory,
            out _,
            ValidOptions(hostKeyAlgorithm: "ssh-rsa"));

        await Assert.ThrowsAsync<SshConnectionException>(() => transport.ExecuteAsync("true"));

        Assert.True(factory.Client.IsDisposed);
    }

    [Fact]
    public async Task Connect_EnforcesHandshakeTimeout()
    {
        var factory = new FakeSshClientFactory
        {
            Client =
            {
                OnConnect = token => Task.Delay(Timeout.InfiniteTimeSpan, token),
            },
        };
        await using var transport = CreateTransport(
            factory,
            out _,
            ValidOptions(connectionTimeout: TimeSpan.FromMilliseconds(30)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.ExecuteAsync("true"))
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(factory.Client.IsDisposed);
    }

    [Fact]
    public async Task ExecuteAsync_HonorsCallerCancellation()
    {
        var factory = new FakeSshClientFactory
        {
            Client =
            {
                OnExecute = async (_, _, token) =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return new SshCommandResult(null, "", "");
                },
            },
        };
        await using var transport = CreateTransport(factory, out _);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => transport.ExecuteAsync("wait-for-test", cancellation.Token))
            .WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task ExecuteAsync_EnforcesCommandTimeout()
    {
        var factory = new FakeSshClientFactory
        {
            Client =
            {
                OnExecute = async (_, _, token) =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return new SshCommandResult(null, "", "");
                },
            },
        };
        await using var transport = CreateTransport(
            factory,
            out _,
            ValidOptions(commandTimeout: TimeSpan.FromMilliseconds(30)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.ExecuteAsync("wait-for-test"))
            .WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task OpenShellAsync_PassesDimensionsAndSupportsResize()
    {
        var factory = new FakeSshClientFactory();
        var shell = new FakeSshShellStream();
        factory.Client.OnOpenShell = dimensions =>
        {
            Assert.Equal(new SshTerminalDimensions(120, 40, 1200, 800), dimensions);
            return shell;
        };
        await using var transport = CreateTransport(factory, out _);

        var session = await transport.OpenShellAsync(new SshTerminalDimensions(120, 40, 1200, 800));
        Assert.Same(shell.Stream, session.Stream);
        session.Resize(new SshTerminalDimensions(100, 30));
        Assert.Equal(new SshTerminalDimensions(100, 30), shell.ResizedTo);

        await session.DisposeAsync();
        Assert.True(shell.IsDisposed);
        var result = await transport.ExecuteAsync("true");
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task MaximumLifetime_DisconnectsAndClosesActiveShell()
    {
        var factory = new FakeSshClientFactory();
        var shell = new FakeSshShellStream();
        factory.Client.OnOpenShell = _ => shell;
        await using var transport = CreateTransport(
            factory,
            out _,
            ValidOptions(maximumLifetime: TimeSpan.FromMilliseconds(50)));

        var session = await transport.OpenShellAsync(new SshTerminalDimensions(80, 24));
        await shell.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(factory.Client.Disconnected);
        Assert.Throws<ObjectDisposedException>(() => session.Stream);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.ExecuteAsync("true"));
    }

    [Fact]
    public async Task DisposeAsync_ClosesClientAndShellAndIsIdempotent()
    {
        var factory = new FakeSshClientFactory();
        var shell = new FakeSshShellStream();
        factory.Client.OnOpenShell = _ => shell;
        var transport = CreateTransport(factory, out _);
        await transport.OpenShellAsync(new SshTerminalDimensions(80, 24));

        await transport.DisposeAsync();
        await transport.DisposeAsync();

        Assert.True(shell.IsDisposed);
        Assert.True(factory.Client.IsDisposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.ExecuteAsync("true"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://device.example.test")]
    [InlineData("device.example.test/path")]
    [InlineData(" device.example.test")]
    public void Options_RejectInvalidHosts(string host)
    {
        var factory = new FakeSshClientFactory();
        Assert.Throws<ArgumentException>(() => CreateTransport(
            factory,
            out _,
            ValidOptions(host: host)));
        Assert.False(factory.WasCreated);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Options_RejectInvalidPorts(int port)
    {
        Assert.ThrowsAny<ArgumentException>(() => CreateTransport(
            new FakeSshClientFactory(),
            out _,
            ValidOptions(port: port)));
    }

    [Theory]
    [InlineData(nameof(SshTransportOptions.ConnectionTimeout))]
    [InlineData(nameof(SshTransportOptions.CommandTimeout))]
    [InlineData(nameof(SshTransportOptions.MaximumLifetime))]
    public void Options_RejectNonPositiveTimeouts(string property)
    {
        var options = ValidOptions(
            connectionTimeout: property == nameof(SshTransportOptions.ConnectionTimeout)
                ? TimeSpan.Zero
                : null,
            commandTimeout: property == nameof(SshTransportOptions.CommandTimeout)
                ? TimeSpan.Zero
                : null,
            maximumLifetime: property == nameof(SshTransportOptions.MaximumLifetime)
                ? TimeSpan.Zero
                : null);
        Assert.ThrowsAny<ArgumentException>(() => CreateTransport(
            new FakeSshClientFactory(),
            out _,
            options));
    }

    [Fact]
    public void Options_RequirePrivateKeyAndSha256Pin()
    {
        Assert.Throws<ArgumentException>(() => CreateTransport(
            new FakeSshClientFactory(),
            out _,
            ValidOptions(privateKeyPem: " ")));
        Assert.Throws<ArgumentNullException>(() => CreateTransport(
            new FakeSshClientFactory(),
            out _,
            new SshTransportOptions
            {
                Host = "device.example.test",
                Username = "openinform",
                PrivateKeyPem = "fake-key-material-for-validation-only",
                HostKeyAlgorithm = "ssh-ed25519",
                HostKeyFingerprint = null!,
            }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ExecuteAsync_RejectsMissingCommand(string? command)
    {
        await using var transport = CreateTransport(new FakeSshClientFactory(), out _);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => transport.ExecuteAsync(command!));
    }

    [Theory]
    [InlineData(0u, 24u)]
    [InlineData(80u, 0u)]
    public void TerminalDimensions_RequireRowsAndColumns(uint columns, uint rows)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalDimensions(columns, rows));
    }

    [Fact]
    public void ConnectionInfo_UsesOnlyPrivateKeyAuthenticationAndConfiguredTimeout()
    {
        using var rsa = RSA.Create(2048);
        var options = ValidOptions(
            privateKeyPem: rsa.ExportRSAPrivateKeyPem(),
            connectionTimeout: TimeSpan.FromSeconds(7));

        var connection = SshNetClientFactory.CreateConnectionInfo(options);

        Assert.Equal(options.Host, connection.Host);
        Assert.Equal(options.Port, connection.Port);
        Assert.Equal(options.Username, connection.Username);
        Assert.Equal(options.ConnectionTimeout, connection.Timeout);
        Assert.Equal(0, connection.RetryAttempts);
        var authentication = Assert.Single(connection.AuthenticationMethods);
        Assert.IsType<PrivateKeyAuthenticationMethod>(authentication);
    }

    private static SshNetTransport CreateTransport(
        FakeSshClientFactory factory,
        out SshTransportOptions options,
        SshTransportOptions? configuredOptions = null)
    {
        options = configuredOptions ?? ValidOptions();
        return new SshNetTransport(options, factory);
    }

    private static SshTransportOptions ValidOptions(
        string host = "device.example.test",
        int port = 22,
        string privateKeyPem = "fake-key-material-for-validation-only",
        SshHostKeyFingerprint? hostKeyFingerprint = null,
        string hostKeyAlgorithm = "ssh-ed25519",
        TimeSpan? connectionTimeout = null,
        TimeSpan? commandTimeout = null,
        TimeSpan? maximumLifetime = null) => new()
        {
            Host = host,
            Port = port,
            Username = "openinform",
            PrivateKeyPem = privateKeyPem,
            HostKeyAlgorithm = hostKeyAlgorithm,
            HostKeyFingerprint = hostKeyFingerprint ?? SshHostKeyFingerprint.FromPublicKey(HostKey),
            ConnectionTimeout = connectionTimeout ?? TimeSpan.FromSeconds(5),
            CommandTimeout = commandTimeout ?? TimeSpan.FromSeconds(5),
            MaximumLifetime = maximumLifetime ?? TimeSpan.FromSeconds(5),
        };

    private sealed class FakeSshClientFactory : ISshClientFactory
    {
        public FakeSshClient Client { get; } = new();

        public bool WasCreated { get; private set; }

        public ISshClient Create(
            SshTransportOptions options,
            Func<ReadOnlyMemory<byte>, string, bool> hostKeyVerifier)
        {
            WasCreated = true;
            Client.HostKeyVerifier = hostKeyVerifier;
            return Client;
        }
    }

    private sealed class FakeSshClient : ISshClient
    {
        public Func<ReadOnlyMemory<byte>, string, bool>? HostKeyVerifier { get; set; }

        public Func<CancellationToken, Task>? OnConnect { get; set; }

        public Func<string, TimeSpan, CancellationToken, Task<SshCommandResult>>? OnExecute { get; set; }

        public Func<SshTerminalDimensions, ISshShellStream>? OnOpenShell { get; set; }

        public bool IsConnected { get; private set; }

        public bool IsDisposed { get; private set; }

        public bool Disconnected { get; private set; }

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            if (HostKeyVerifier?.Invoke(HostKey, "ssh-ed25519") == false)
            {
                throw new SshConnectionException("The host key does not match the configured pin.");
            }

            if (OnConnect is not null)
            {
                await OnConnect(cancellationToken);
            }

            IsConnected = true;
        }

        public void Disconnect()
        {
            Disconnected = true;
            IsConnected = false;
        }

        public Task<SshCommandResult> ExecuteAsync(
            string command,
            TimeSpan commandTimeout,
            CancellationToken cancellationToken) =>
            OnExecute?.Invoke(command, commandTimeout, cancellationToken) ??
            Task.FromResult(new SshCommandResult(0, "", ""));

        public ISshShellStream OpenShell(SshTerminalDimensions dimensions) =>
            OnOpenShell?.Invoke(dimensions) ?? new FakeSshShellStream();

        public void Dispose()
        {
            IsDisposed = true;
            Disconnect();
        }
    }

    private sealed class FakeSshShellStream : ISshShellStream
    {
        private readonly MemoryStream _stream = new();

        public Stream Stream => _stream;

        public SshTerminalDimensions? ResizedTo { get; private set; }

        public bool IsDisposed { get; private set; }

        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Resize(SshTerminalDimensions dimensions) => ResizedTo = dimensions;

        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            _stream.Dispose();
            Disposed.TrySetResult();
        }
    }
}
