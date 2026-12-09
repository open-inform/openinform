using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenInform.Server.Ssh;

namespace OpenInform.SshBroker;

public sealed class SshBrokerServer(
    IOptions<SshBrokerOptions> options,
    Func<SshTransportOptions, ISshTransport> transportFactory) : BackgroundService
{
    private readonly SshBrokerOptions _options = options.Value;
    private Socket? _listener;
    private int _connections;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SshBrokerSocket.PrepareServerSocket(_options);
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(_options.SocketPath));
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The private SSH broker requires Unix domain sockets.");
        SshBrokerSocket.SetSocketPermissions(_options.SocketPath);
        _listener.Listen(SshBrokerOptions.MaximumConnections);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var socket = await _listener.AcceptAsync(stoppingToken).ConfigureAwait(false);
                if (Interlocked.Increment(ref _connections) > SshBrokerOptions.MaximumConnections)
                {
                    Interlocked.Decrement(ref _connections);
                    socket.Dispose();
                    continue;
                }

                _ = RunConnectionAsync(socket, stoppingToken);
            }
        }
        finally
        {
            _listener.Dispose();
            if (File.Exists(_options.SocketPath))
                File.Delete(_options.SocketPath);
        }
    }

    private async Task RunConnectionAsync(Socket socket, CancellationToken stoppingToken)
    {
        try
        {
            using (socket)
            await using (var stream = new NetworkStream(socket, ownsSocket: false))
            {
                using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                var open = await SshBrokerProtocol.ReadFrameAsync(
                    stream, SshBrokerProtocol.MaximumOpenBytes, handshakeTimeout.Token).ConfigureAwait(false);
                if (open.Kind != SshBrokerFrameKind.Text)
                    throw new InvalidDataException("The broker request must be a JSON control frame.");
                var request = JsonSerializer.Deserialize<SshBrokerOpenRequest>(open.Payload)
                    ?? throw new InvalidDataException("The broker request is empty.");
                await using var transport = transportFactory(request.ToOptions());
                await using var shell = await transport.OpenShellAsync(new(80, 24), stoppingToken).ConfigureAwait(false);
                await SshBrokerProtocol.WriteTextAsync(stream, new { type = "ready" }, stoppingToken).ConfigureAwait(false);
                await RunShellAsync(stream, shell, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            await TrySendErrorAsync(socket).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _connections);
        }
    }

    private static async Task RunShellAsync(
        NetworkStream stream,
        ISshShellSession shell,
        CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var frames = Channel.CreateBounded<SshBrokerFrame>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        var output = Task.Run(async () =>
        {
            var buffer = new byte[SshBrokerOptions.MaximumFrameBytes];
            while (true)
            {
                var count = await shell.Stream.ReadAsync(buffer, lifetime.Token).ConfigureAwait(false);
                if (count == 0)
                {
                    await frames.Writer.WriteAsync(
                        new(SshBrokerFrameKind.Text, JsonSerializer.SerializeToUtf8Bytes(new { type = "close" })),
                        lifetime.Token).ConfigureAwait(false);
                    frames.Writer.TryComplete();
                    return;
                }
                await frames.Writer.WriteAsync(
                    new(SshBrokerFrameKind.Binary, buffer[..count].ToArray()), lifetime.Token).ConfigureAwait(false);
            }
        });
        var writer = Task.Run(async () =>
        {
            await foreach (var frame in frames.Reader.ReadAllAsync(lifetime.Token).ConfigureAwait(false))
                await SshBrokerProtocol.WriteFrameAsync(stream, frame, lifetime.Token).ConfigureAwait(false);
        });
        var input = Task.Run(async () =>
        {
            while (true)
            {
                var frame = await SshBrokerProtocol.ReadFrameAsync(
                    stream, SshBrokerOptions.MaximumFrameBytes, lifetime.Token).ConfigureAwait(false);
                if (frame.Kind == SshBrokerFrameKind.Binary)
                {
                    if (frame.Payload.Length == 0)
                        throw new InvalidDataException("An empty terminal frame is not valid.");
                    await shell.Stream.WriteAsync(frame.Payload, lifetime.Token).ConfigureAwait(false);
                    continue;
                }

                if (frame.Payload.Length > SshBrokerProtocol.MaximumControlBytes)
                    throw new InvalidDataException("The terminal control frame is too large.");
                using var document = JsonDocument.Parse(frame.Payload);
                var type = SshBrokerProtocol.ReadControlType(frame.Payload);
                if (type == "close")
                {
                    frames.Writer.TryComplete();
                    return;
                }
                if (type != "resize")
                    throw new InvalidDataException("The terminal control type is unknown.");
                var root = document.RootElement;
                shell.Resize(new(
                    GetDimension(root, "columns"),
                    GetDimension(root, "rows"),
                    GetDimension(root, "widthPixels"),
                    GetDimension(root, "heightPixels")));
            }
        });

        try
        {
            await Task.WhenAny(output, writer, input).ConfigureAwait(false);
            await lifetime.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(output, writer, input).ConfigureAwait(false);
        }
        finally
        {
            frames.Writer.TryComplete();
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
    }

    private static uint GetDimension(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var property) ||
            !property.TryGetUInt32(out var value))
            throw new InvalidDataException("The terminal dimensions are invalid.");
        return value;
    }

    private static async Task TrySendErrorAsync(Socket socket)
    {
        if (!socket.Connected)
            return;
        try
        {
            using var stream = new NetworkStream(socket, ownsSocket: false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await SshBrokerProtocol.WriteTextAsync(stream, new { type = "error", error = "connection-failed" }, timeout.Token)
                .ConfigureAwait(false);
        }
        catch
        {
            // The peer may already have disconnected.
        }
    }
}
