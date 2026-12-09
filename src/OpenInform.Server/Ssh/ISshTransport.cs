namespace OpenInform.Server.Ssh;

/// <summary>Executes commands and opens shells on one fixed device endpoint.</summary>
public interface ISshTransport : IAsyncDisposable
{
    Task<SshCommandResult> ExecuteAsync(string command, CancellationToken cancellationToken = default);

    Task<ISshShellSession> OpenShellAsync(
        SshTerminalDimensions dimensions,
        CancellationToken cancellationToken = default);
}

public interface ISshShellSession : IAsyncDisposable
{
    Stream Stream { get; }

    void Resize(SshTerminalDimensions dimensions);
}

public sealed record SshCommandResult(int? ExitCode, string StandardOutput, string StandardError);

public sealed record SshTerminalDimensions
{
    public SshTerminalDimensions(uint columns, uint rows, uint widthPixels = 0, uint heightPixels = 0)
    {
        if (columns == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(columns));
        }

        if (rows == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rows));
        }

        Columns = columns;
        Rows = rows;
        WidthPixels = widthPixels;
        HeightPixels = heightPixels;
    }

    public uint Columns { get; }

    public uint Rows { get; }

    public uint WidthPixels { get; }

    public uint HeightPixels { get; }
}
