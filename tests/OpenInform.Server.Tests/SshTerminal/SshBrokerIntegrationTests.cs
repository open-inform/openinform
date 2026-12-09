using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenInform.Server.Ssh;
using OpenInform.SshBroker;

namespace OpenInform.Server.Tests.SshTerminal;

public sealed class SshBrokerIntegrationTests
{
    [Fact]
    public async Task UnixSocket_TransportsPrivateOptionsAndEchoesBoundedBinaryFrames()
    {
        if (OperatingSystem.IsWindows())
            return;
        var directory = Path.Combine(Path.GetTempPath(), $"oi-{Guid.NewGuid():N}");
        var socketPath = Path.Combine(directory, "broker.sock");
        var factory = new FakeTransportFactory();
        var host = Host.CreateDefaultBuilder().ConfigureServices(services =>
        {
            services.Configure<SshBrokerOptions>(options => options.SocketPath = socketPath);
            services.AddSingleton<Func<SshTransportOptions, ISshTransport>>(_ => factory.Create);
            services.AddHostedService<SshBrokerServer>();
        }).Build();
        await host.StartAsync();
        try
        {
            await WaitForSocketAsync(socketPath);
            var privateModes = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Assert.Equal(privateModes, File.GetUnixFileMode(directory));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(socketPath));
            var client = new SshBrokerClient(Microsoft.Extensions.Options.Options.Create(
                new SshBrokerOptions { SocketPath = socketPath }));
            await using var session = await client.OpenShellAsync(Options(), new(80, 24));
            Assert.Equal("fixed-device.example.test", factory.Options!.Host);
            Assert.Equal("fake-private-key-for-ipc-only", factory.Options.PrivateKeyPem);
            Assert.Equal("ssh-ed25519", factory.Options.HostKeyAlgorithm);
            Assert.Equal(SshHostKeyFingerprint.FromPublicKey(new byte[32]).Value, factory.Options.HostKeyFingerprint.Value);

            var input = "bounded terminal bytes"u8.ToArray();
            await session.WriteInputAsync(input);
            var buffer = new byte[input.Length];
            await session.Stream.ReadExactlyAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(input, buffer);
            await session.CloseAsync();
        }
        finally
        {
            await host.StopAsync();
            host.Dispose();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Client_RejectsWorldAccessibleSocketDirectory()
    {
        if (OperatingSystem.IsWindows())
            return;
        var directory = Path.Combine(Path.GetTempPath(), $"oi-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "broker.sock");
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        File.WriteAllBytes(path, []);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        try
        {
            var client = new SshBrokerClient(Microsoft.Extensions.Options.Options.Create(
                new SshBrokerOptions { SocketPath = path }));
            await Assert.ThrowsAsync<IOException>(() => client.OpenShellAsync(Options(), new(80, 24)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SshTransportOptions Options() => new()
    {
        Host = "fixed-device.example.test",
        Username = "openinform",
        PrivateKeyPem = "fake-private-key-for-ipc-only",
        HostKeyAlgorithm = "ssh-ed25519",
        HostKeyFingerprint = SshHostKeyFingerprint.FromPublicKey(new byte[32]),
    };

    private static async Task WaitForSocketAsync(string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!File.Exists(path))
            await Task.Delay(20, timeout.Token);
    }

    private sealed class FakeTransportFactory
    {
        public SshTransportOptions? Options { get; private set; }
        public ISshTransport Create(SshTransportOptions options)
        {
            Options = options;
            return new FakeTransport();
        }
    }

    private sealed class FakeTransport : ISshTransport
    {
        public Task<SshCommandResult> ExecuteAsync(string command, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SshCommandResult(0, command, ""));
        public Task<ISshShellSession> OpenShellAsync(
            SshTerminalDimensions dimensions,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ISshShellSession>(new EchoShell());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class EchoShell : ISshShellSession
    {
        public Stream Stream { get; } = new TestShellStream();
        public void Resize(SshTerminalDimensions dimensions) { }
        public ValueTask DisposeAsync()
        {
            ((TestShellStream)Stream).Complete();
            return ValueTask.CompletedTask;
        }
    }
}
