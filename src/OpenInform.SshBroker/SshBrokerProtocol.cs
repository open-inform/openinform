using System.Text;
using System.Text.Json;
using OpenInform.Server.Ssh;

namespace OpenInform.SshBroker;

internal enum SshBrokerFrameKind : byte
{
    Binary = 0,
    Text = 1,
}

internal readonly record struct SshBrokerFrame(SshBrokerFrameKind Kind, byte[] Payload);

internal static class SshBrokerProtocol
{
    public const int MaximumControlBytes = 1024;
    public const int MaximumOpenBytes = 32 * 1024;

    public static async ValueTask WriteFrameAsync(
        Stream stream,
        SshBrokerFrame frame,
        CancellationToken cancellationToken)
    {
        if (frame.Payload.Length > SshBrokerOptions.MaximumFrameBytes)
            throw new InvalidDataException("The broker frame exceeds the configured limit.");

        var header = new byte[5];
        header[0] = (byte)frame.Kind;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), frame.Payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(frame.Payload, cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask<SshBrokerFrame> ReadFrameAsync(
        Stream stream,
        int maximumPayloadBytes,
        CancellationToken cancellationToken)
    {
        var header = new byte[5];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (header[0] > (byte)SshBrokerFrameKind.Text)
            throw new InvalidDataException("The broker frame type is unknown.");
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
        if (length < 0 || length > maximumPayloadBytes)
            throw new InvalidDataException("The broker frame exceeds the configured limit.");
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return new SshBrokerFrame((SshBrokerFrameKind)header[0], payload);
    }

    public static ValueTask WriteTextAsync(Stream stream, object value, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value);
        if (payload.Length > MaximumControlBytes)
            throw new InvalidDataException("The broker control message is too large.");
        return WriteFrameAsync(stream, new(SshBrokerFrameKind.Text, payload), cancellationToken);
    }

    public static string ReadControlType(ReadOnlySpan<byte> payload)
    {
        using var document = JsonDocument.Parse(payload.ToArray());
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("The broker control message has no valid type.");
        return type.GetString()!;
    }
}

internal sealed record SshBrokerOpenRequest(
    string Host,
    int Port,
    string Username,
    string PrivateKeyPem,
    string HostKeyAlgorithm,
    string HostKeySha256Fingerprint,
    TimeSpan ConnectionTimeout,
    TimeSpan CommandTimeout,
    TimeSpan MaximumLifetime)
{
    public static SshBrokerOpenRequest FromOptions(SshTransportOptions options) => new(
        options.Host,
        options.Port,
        options.Username,
        options.PrivateKeyPem,
        options.HostKeyAlgorithm,
        options.HostKeyFingerprint.Value,
        options.ConnectionTimeout,
        options.CommandTimeout,
        options.MaximumLifetime);

    public SshTransportOptions ToOptions() => new()
    {
        Host = Host,
        Port = Port,
        Username = Username,
        PrivateKeyPem = PrivateKeyPem,
        HostKeyAlgorithm = HostKeyAlgorithm,
        HostKeyFingerprint = SshHostKeyFingerprint.Parse(HostKeySha256Fingerprint),
        ConnectionTimeout = ConnectionTimeout,
        CommandTimeout = CommandTimeout,
        MaximumLifetime = MaximumLifetime,
    };
}

public interface ISshBrokerShellSession : ISshShellSession
{
    ValueTask WriteInputAsync(ReadOnlyMemory<byte> input, CancellationToken cancellationToken = default);

    ValueTask ResizeAsync(SshTerminalDimensions dimensions, CancellationToken cancellationToken = default)
    {
        Resize(dimensions);
        return ValueTask.CompletedTask;
    }

    ValueTask CloseAsync(CancellationToken cancellationToken = default);
}
