namespace OpenInform.Server.Ssh;

public sealed class SshTransportOptions
{
    private static readonly TimeSpan MaximumTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1d);

    public required string Host { get; init; }

    public int Port { get; init; } = 22;

    public required string Username { get; init; }

    public required string PrivateKeyPem { get; init; }

    public required string HostKeyAlgorithm { get; init; }

    public required SshHostKeyFingerprint HostKeyFingerprint { get; init; }

    /// <summary>Limits the complete connection and authentication handshake.</summary>
    public TimeSpan ConnectionTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan MaximumLifetime { get; init; } = TimeSpan.FromMinutes(15);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) ||
            !string.Equals(Host, Host.Trim(), StringComparison.Ordinal) ||
            Uri.CheckHostName(Host) == UriHostNameType.Unknown)
        {
            throw new ArgumentException("Host must be a DNS name or IP address, not a URL.", nameof(Host));
        }

        if (Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port));
        }

        if (string.IsNullOrWhiteSpace(Username) ||
            !string.Equals(Username, Username.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("Username cannot be empty or surrounded by whitespace.", nameof(Username));
        }

        if (string.IsNullOrWhiteSpace(PrivateKeyPem))
        {
            throw new ArgumentException("A private key is required; password authentication is not supported.", nameof(PrivateKeyPem));
        }

        if (HostKeyAlgorithm is not ("ssh-ed25519" or "ssh-rsa"
            or "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521"))
        {
            throw new ArgumentException("The pinned host-key algorithm is not supported.", nameof(HostKeyAlgorithm));
        }

        ArgumentNullException.ThrowIfNull(HostKeyFingerprint);
        ValidateTimeout(ConnectionTimeout, nameof(ConnectionTimeout));
        ValidateTimeout(CommandTimeout, nameof(CommandTimeout));
        ValidateTimeout(MaximumLifetime, nameof(MaximumLifetime));
    }

    private static void ValidateTimeout(TimeSpan value, string name)
    {
        if (value <= TimeSpan.Zero || value > MaximumTimerDuration)
        {
            throw new ArgumentOutOfRangeException(name, "The timeout must be positive and supported by the system timer.");
        }
    }
}
