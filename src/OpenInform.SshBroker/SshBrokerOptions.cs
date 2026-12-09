using System.Net.Sockets;

namespace OpenInform.SshBroker;

public sealed class SshBrokerOptions
{
    public const string SectionName = "SshBroker";
    public const int MaximumConnections = 16;
    public const int MaximumFrameBytes = 16 * 1024;

    public string SocketPath { get; set; } = DefaultSocketPath();

    public static string DefaultSocketPath()
    {
        var stateDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrWhiteSpace(stateDirectory))
        {
            stateDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "state");
        }

        return Path.Combine(stateDirectory, "openinform-ssh-broker", "broker.sock");
    }

    internal string Validate()
    {
        if (!Path.IsPathFullyQualified(SocketPath))
            throw new InvalidOperationException("The broker socket path must be absolute.");
        if (SocketPath.Length > 100)
            throw new InvalidOperationException("The broker socket path exceeds the portable Unix-socket limit.");

        var directory = Path.GetDirectoryName(SocketPath);
        if (string.IsNullOrEmpty(directory) || directory == Path.GetPathRoot(SocketPath))
            throw new InvalidOperationException("The broker socket requires a dedicated owner-only directory.");
        return directory;
    }
}

internal static class SshBrokerSocket
{
    private const UnixFileMode OwnerDirectory =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerSocket = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static string PrepareServerSocket(SshBrokerOptions options)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The private SSH broker requires Unix domain sockets.");
        var directory = options.Validate();
        var info = new DirectoryInfo(directory);
        if (info.Exists && info.LinkTarget is not null)
            throw new InvalidOperationException("The broker socket directory cannot be a symbolic link.");

        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, OwnerDirectory);
        if (File.Exists(options.SocketPath))
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                probe.Connect(new UnixDomainSocketEndPoint(options.SocketPath));
                throw new IOException("Another broker is already listening on the configured socket.");
            }
            catch (SocketException)
            {
                File.Delete(options.SocketPath);
            }
        }

        return directory;
    }

    public static void SetSocketPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The private SSH broker requires Unix domain sockets.");
        File.SetUnixFileMode(path, OwnerSocket);
    }

    public static void ValidateClientSocket(SshBrokerOptions options)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The private SSH broker requires Unix domain sockets.");
        options.Validate();
        var directory = Path.GetDirectoryName(options.SocketPath)!;
        if (new DirectoryInfo(directory).LinkTarget is not null ||
            (File.GetUnixFileMode(directory) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                                               UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new IOException("The broker socket directory is not private to its owner.");
        if ((File.GetUnixFileMode(options.SocketPath) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                                                        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new IOException("The broker socket is not private to its owner.");
    }
}
