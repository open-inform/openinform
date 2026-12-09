namespace OpenInform.Server.Services.SshTerminal;

public sealed class SshTerminalOptions
{
    public const string SectionName = "SshTerminal";

    public bool Enabled { get; set; }
    public bool ManageBrokerProcess { get; set; } = true;
    public string BrokerHostPath { get; set; } = Path.Combine(
        AppContext.BaseDirectory, "OpenInform.SshBroker.Host.dll");
    public string DotnetPath { get; set; } = "dotnet";
    public TimeSpan GrantLifetime { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan AbsoluteTimeout { get; set; } = TimeSpan.FromMinutes(15);
    public int MaximumSessions { get; set; } = 8;
    public int MaximumSessionsPerUserAndDevice { get; set; } = 2;
    public int MaximumFrameBytes { get; set; } = 16 * 1024;
    public int OutputQueueCapacity { get; set; } = 64;

    internal void Validate()
    {
        ValidateTimeout(GrantLifetime, TimeSpan.FromSeconds(120), nameof(GrantLifetime));
        ValidateTimeout(IdleTimeout, TimeSpan.FromHours(1), nameof(IdleTimeout));
        ValidateTimeout(AbsoluteTimeout, TimeSpan.FromHours(24), nameof(AbsoluteTimeout));
        if (MaximumSessions is < 1 or > 64 || MaximumSessionsPerUserAndDevice is < 1 or > 16 ||
            MaximumSessionsPerUserAndDevice > MaximumSessions)
            throw new InvalidOperationException("The terminal session limits are invalid.");
        if (MaximumFrameBytes is < 256 or > 16 * 1024)
            throw new InvalidOperationException("Terminal frames must be between 256 bytes and 16 KiB.");
        if (OutputQueueCapacity is < 1 or > 256)
            throw new InvalidOperationException("The terminal output queue capacity is invalid.");
    }

    private static void ValidateTimeout(TimeSpan value, TimeSpan maximum, string name)
    {
        if (value < TimeSpan.FromMilliseconds(20) || value > maximum)
            throw new InvalidOperationException($"{name} is outside the supported range.");
    }
}
