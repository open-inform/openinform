using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using OpenInform.Server.Ssh;
using OpenInform.SshBroker;

namespace OpenInform.Server.Services.SshTerminal;

public interface ISshTerminalBroker
{
    Task<ISshBrokerShellSession> OpenShellAsync(
        SshTransportOptions options,
        SshTerminalDimensions dimensions,
        CancellationToken cancellationToken);
}

public sealed class UnixSocketSshTerminalBroker(SshBrokerClient client) : ISshTerminalBroker
{
    public Task<ISshBrokerShellSession> OpenShellAsync(
        SshTransportOptions options,
        SshTerminalDimensions dimensions,
        CancellationToken cancellationToken) =>
        client.OpenShellAsync(options, dimensions, cancellationToken);
}

public sealed class SshTerminalService(
    Ssh.IDeviceSshConnections connections,
    ISshTerminalBroker broker,
    ISshSessionAuditor auditor,
    SshTerminalSessionLimiter limiter,
    IOptions<SshTerminalOptions> options,
    TimeProvider time)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly SshTerminalOptions _options = options.Value;

    public async Task RunAsync(SshTerminalGrant grant, HttpContext context)
    {
        _options.Validate();
        WebSocket? webSocket = null;
        ISshBrokerShellSession? shell = null;
        IDisposable? lease = null;
        long? auditId = null;
        var outcome = "connection-failed";
        try
        {
            var connection = await connections.GetConnectionOptionsAsync(grant.DeviceId, context.RequestAborted);
            var source = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            auditId = await auditor.StartAsync(
                grant, source, connection.HostKeyFingerprint.Value, context.RequestAborted);
            webSocket = await context.WebSockets.AcceptWebSocketAsync();
            lease = limiter.TryAcquire(grant.UserId, grant.DeviceId);
            if (lease is null)
            {
                outcome = "session-limit";
                return;
            }

            shell = await broker.OpenShellAsync(connection, new(80, 24), context.RequestAborted);
            outcome = "closed";
            await RelayAsync(webSocket, shell, reason => outcome = reason, context.RequestAborted);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            outcome = "protocol-error";
        }
        catch (WebSocketException)
        {
            outcome = "cancelled";
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            outcome = "cancelled";
        }
        catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException or ArgumentException or JsonException)
        {
            outcome = "connection-failed";
        }
        finally
        {
            if (shell is not null)
                await shell.DisposeAsync();
            lease?.Dispose();
            if (webSocket is not null)
            {
                await FinishWebSocketAsync(webSocket, outcome);
                webSocket.Dispose();
            }
            if (auditId is { } id)
                await auditor.CompleteAsync(id, outcome);
        }
    }

    private async Task RelayAsync(
        WebSocket webSocket,
        ISshBrokerShellSession shell,
        Action<string> setOutcome,
        CancellationToken requestAborted)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        var started = time.GetUtcNow();
        var lastActivity = started;
        var activityLock = new object();
        var output = Channel.CreateBounded<(WebSocketMessageType Type, byte[] Payload)>(
            new BoundedChannelOptions(_options.OutputQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            });

        void Activity()
        {
            lock (activityLock)
                lastActivity = time.GetUtcNow();
        }

        var inputTask = ReceiveBrowserAsync(webSocket, shell, lifetime.Token);
        var outputTask = ReadShellAsync(shell.Stream, output.Writer, lifetime.Token);
        var writerTask = WriteBrowserAsync(webSocket, output.Reader, lifetime.Token);
        var watchdogTask = WatchdogAsync(lifetime, () =>
        {
            lock (activityLock)
                return (started, lastActivity);
        }, setOutcome);

        await Task.WhenAny(inputTask, outputTask, writerTask, watchdogTask);
        await lifetime.CancelAsync();
        output.Writer.TryComplete();
        try
        {
            await Task.WhenAll(inputTask, outputTask, writerTask, watchdogTask);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }

        async Task ReceiveBrowserAsync(WebSocket socket, ISshBrokerShellSession session, CancellationToken ct)
        {
            var buffer = new byte[_options.MaximumFrameBytes + 1];
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await session.CloseAsync(CancellationToken.None);
                    return;
                }
                if (!result.EndOfMessage)
                    throw new InvalidDataException("Fragmented terminal messages are not accepted.");
                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    if (result.Count is 0 || result.Count > _options.MaximumFrameBytes)
                        throw new InvalidDataException("The terminal frame size is invalid.");
                    await session.WriteInputAsync(buffer.AsMemory(0, result.Count), ct);
                    Activity();
                    continue;
                }

                if (result.Count > SshBrokerControl.MaximumBytes)
                    throw new InvalidDataException("The terminal control message is too large.");
                using var document = JsonDocument.Parse(StrictUtf8.GetString(buffer, 0, result.Count));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("The terminal control message is invalid.");
                if (type.GetString() == "close")
                {
                    await session.CloseAsync(ct);
                    return;
                }
                if (type.GetString() != "resize")
                    throw new InvalidDataException("The terminal control type is unknown.");
                await session.ResizeAsync(new(
                    Dimension(root, "columns"), Dimension(root, "rows"),
                    Dimension(root, "widthPixels"), Dimension(root, "heightPixels")), ct);
                Activity();
            }
        }

        async Task ReadShellAsync(
            Stream stream,
            ChannelWriter<(WebSocketMessageType Type, byte[] Payload)> writer,
            CancellationToken ct)
        {
            var buffer = new byte[_options.MaximumFrameBytes];
            while (true)
            {
                var count = await stream.ReadAsync(buffer, ct);
                if (count == 0)
                {
                    writer.TryComplete();
                    return;
                }
                await writer.WriteAsync((WebSocketMessageType.Binary, buffer[..count].ToArray()), ct);
                Activity();
            }
        }

        static async Task WriteBrowserAsync(
            WebSocket socket,
            ChannelReader<(WebSocketMessageType Type, byte[] Payload)> reader,
            CancellationToken ct)
        {
            await foreach (var frame in reader.ReadAllAsync(ct))
                await socket.SendAsync(frame.Payload, frame.Type, true, ct);
        }

        async Task WatchdogAsync(
            CancellationTokenSource session,
            Func<(DateTimeOffset Started, DateTimeOffset LastActivity)> getActivity,
            Action<string> timeout)
        {
            var interval = TimeSpan.FromMilliseconds(Math.Clamp(_options.IdleTimeout.TotalMilliseconds / 4, 20, 1000));
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(session.Token))
            {
                var now = time.GetUtcNow();
                var (start, activity) = getActivity();
                if (now - activity >= _options.IdleTimeout)
                {
                    timeout("idle-timeout");
                    await session.CancelAsync();
                    return;
                }
                if (now - start >= _options.AbsoluteTimeout)
                {
                    timeout("session-timeout");
                    await session.CancelAsync();
                    return;
                }
            }
        }
    }

    private static uint Dimension(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || !value.TryGetUInt32(out var dimension))
            throw new InvalidDataException("The terminal dimensions are invalid.");
        return dimension;
    }

    private static async Task FinishWebSocketAsync(WebSocket webSocket, string outcome)
    {
        if (webSocket.State is WebSocketState.Closed or WebSocketState.Aborted)
            return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (outcome != "closed")
            {
                var payload = JsonSerializer.SerializeToUtf8Bytes(new { type = "error", error = outcome });
                await webSocket.SendAsync(payload, WebSocketMessageType.Text, true, timeout.Token);
            }
            if (webSocket.State is WebSocketState.Open or WebSocketState.CloseSent)
                await webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, outcome, timeout.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }
}

internal static class SshBrokerControl
{
    public const int MaximumBytes = 1024;
}
