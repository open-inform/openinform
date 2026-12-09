using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using OpenInform.Server.Ssh;

namespace OpenInform.SshBroker;

public sealed class SshBrokerClient(IOptions<SshBrokerOptions> options)
{
    private readonly SshBrokerOptions _options = options.Value;

    public async Task<ISshBrokerShellSession> OpenShellAsync(
        SshTransportOptions connection,
        SshTerminalDimensions dimensions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(dimensions);
        SshBrokerSocket.ValidateClientSocket(_options);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_options.SocketPath), cancellationToken)
                .ConfigureAwait(false);
            var stream = new NetworkStream(socket, ownsSocket: true);
            await SshBrokerProtocol.WriteTextAsync(
                stream,
                SshBrokerOpenRequest.FromOptions(connection),
                cancellationToken).ConfigureAwait(false);
            using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            handshakeTimeout.CancelAfter(connection.ConnectionTimeout);
            var response = await SshBrokerProtocol.ReadFrameAsync(
                stream,
                SshBrokerProtocol.MaximumControlBytes,
                handshakeTimeout.Token).ConfigureAwait(false);
            if (response.Kind != SshBrokerFrameKind.Text)
                throw new InvalidDataException("The broker returned an invalid handshake response.");
            var responseType = SshBrokerProtocol.ReadControlType(response.Payload);
            if (responseType == "error")
                throw new IOException("The broker could not open the device shell.");
            if (responseType != "ready")
                throw new InvalidDataException("The broker handshake was not accepted.");
            return new SshBrokerClientSession(socket, stream, cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

internal sealed class SshBrokerClientSession : ISshBrokerShellSession
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly Channel<ReadOnlyMemory<byte>> _output = Channel.CreateBounded<ReadOnlyMemory<byte>>(
        new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime;
    private readonly Task _receiveLoop;
    private int _disposed;

    public SshBrokerClientSession(
        Socket socket,
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        _socket = socket;
        _stream = stream;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Stream = new BrokerOutputStream(_output.Reader);
        _receiveLoop = ReceiveAsync();
    }

    public Stream Stream { get; }

    public async ValueTask WriteInputAsync(ReadOnlyMemory<byte> input, CancellationToken cancellationToken = default)
    {
        if (input.IsEmpty || input.Length > SshBrokerOptions.MaximumFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(input));
        await SendAsync(new(SshBrokerFrameKind.Binary, input.ToArray()), cancellationToken).ConfigureAwait(false);
    }

    public void Resize(SshTerminalDimensions dimensions) =>
        ResizeAsync(dimensions, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public async ValueTask ResizeAsync(SshTerminalDimensions dimensions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        await SendControlAsync(new
        {
            type = "resize",
            columns = dimensions.Columns,
            rows = dimensions.Rows,
            widthPixels = dimensions.WidthPixels,
            heightPixels = dimensions.HeightPixels,
        }, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask CloseAsync(CancellationToken cancellationToken = default) =>
        SendControlAsync(new { type = "close" }, cancellationToken);

    private ValueTask SendControlAsync(object value, CancellationToken cancellationToken)
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value);
        return SendAsync(new(SshBrokerFrameKind.Text, payload), cancellationToken);
    }

    private async ValueTask SendAsync(SshBrokerFrame frame, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SshBrokerProtocol.WriteFrameAsync(_stream, frame, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReceiveAsync()
    {
        Exception? failure = null;
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                var frame = await SshBrokerProtocol.ReadFrameAsync(
                    _stream,
                    SshBrokerOptions.MaximumFrameBytes,
                    _lifetime.Token).ConfigureAwait(false);
                if (frame.Kind == SshBrokerFrameKind.Binary)
                {
                    if (frame.Payload.Length == 0)
                        throw new InvalidDataException("An empty broker data frame is not valid.");
                    await _output.Writer.WriteAsync(frame.Payload, _lifetime.Token).ConfigureAwait(false);
                    continue;
                }

                if (frame.Payload.Length > SshBrokerProtocol.MaximumControlBytes)
                    throw new InvalidDataException("The broker control frame is too large.");
                var type = SshBrokerProtocol.ReadControlType(frame.Payload);
                if (type == "close")
                    break;
                if (type == "error")
                    throw new IOException("The broker reported a terminal failure.");
                throw new InvalidDataException("The broker control type is unknown.");
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or SocketException)
        {
            failure = exception;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        finally
        {
            _output.Writer.TryComplete(failure);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        _socket.Close();
        try
        {
            await _receiveLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        _output.Writer.TryComplete();
        _stream.Dispose();
        _socket.Dispose();
        _lifetime.Dispose();
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }
}

internal sealed class BrokerOutputStream(ChannelReader<ReadOnlyMemory<byte>> reader) : Stream
{
    private ReadOnlyMemory<byte> _current;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
            return 0;
        if (_current.IsEmpty)
        {
            if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                return 0;
            if (!reader.TryRead(out _current))
                return 0;
        }
        var count = Math.Min(buffer.Length, _current.Length);
        _current[..count].CopyTo(buffer);
        _current = _current[count..];
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
