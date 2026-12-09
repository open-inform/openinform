using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services.SshHardening;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Tests;

internal sealed class FakeDropbearSystemCfgAdapter : IDropbearSystemCfgAdapter
{
    public bool PersistenceValidated => true;
    public string BackupCommand => "backup-test-system-cfg";

    public IReadOnlyDictionary<string, string> IntendedSettings(bool hardened) =>
        new Dictionary<string, string> { ["sshd.auth.passwd"] = hardened ? "disabled" : "enabled" };

    public IReadOnlyList<string> BuildPersistenceCommands(bool hardened) =>
        [$"persist-{(hardened ? "True" : "False")}"];

    public IReadOnlyList<string> BuildDaemonCommands(bool hardened) =>
        [hardened ? "/usr/sbin/dropbear -s -j -k -D" : "/usr/sbin/dropbear -D"];

    public DropbearSshBackup? LastRollbackBackup { get; private set; }

    public IReadOnlyList<string> BuildRollbackCommands(DropbearSshBackup backup)
    {
        LastRollbackBackup = backup;
        return ["persist-False", "/usr/sbin/dropbear -D"];
    }
}

internal sealed class FakeSshProfileResolver(
    ISshHardeningDeviceProfile? profile = null,
    IDropbearSystemCfgAdapter? adapter = null) : ISshHardeningProfileResolver
{
    private readonly ISshHardeningDeviceProfile? _profile = profile ?? new DropbearSshDeviceProfile(
        "TESTDROP",
        "1.0.0",
        hardwareValidated: true,
        "Synthetic test profile; not a hardware support claim.",
        adapter ?? new FakeDropbearSystemCfgAdapter());

    public ISshHardeningDeviceProfile? Find(Device device) =>
        device.Model == "TESTDROP" && device.FirmwareVersion == "1.0.0" ? _profile : null;
}

internal sealed class FakeSshBootstrapClient : ISshBootstrapClient
{
    public List<string> Commands { get; } = [];
    public SshHostKeyObservation Observation { get; set; } = null!;
    public Func<string, bool>? FailCommand { get; set; }
    public Func<string, string>? Output { get; set; }
    public bool PasswordWasSupplied { get; private set; } = true;

    public Task<SshHostKeyObservation> ObserveHostKeyAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default) => Task.FromResult(Observation);

    public Task<SshCommandResult> ExecuteAsync(
        SshBootstrapRequest request,
        string command,
        CancellationToken cancellationToken = default)
    {
        Commands.Add(command);
        PasswordWasSupplied &= !string.IsNullOrEmpty(request.Password);
        if (FailCommand?.Invoke(command) == true)
        {
            return Task.FromResult(new SshCommandResult(1, "", "raw-device-error"));
        }

        var output = Output?.Invoke(command) ?? (command == DropbearSshCommands.VerifyRoot ? "0\n" : "");
        return Task.FromResult(new SshCommandResult(0, output, ""));
    }
}

internal sealed class FakeDeviceSshConnections : IDeviceSshConnections
{
    private readonly HashSet<int> _failedConnections = [];

    public required DeviceSshCredential Credential { get; init; }
    public required SshTransportOptions Options { get; init; }
    public List<string> Commands { get; } = [];
    public int ConnectCount { get; private set; }
    public int? FailConnectAt { get; set; }
    public Func<string, bool>? FailCommand { get; set; }
    public Func<string, bool>? BlockCommand { get; set; }
    public TaskCompletionSource BlockEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _blockStarted;

    public Task<ISshTransport> ConnectAsync(int deviceId, CancellationToken cancellationToken = default)
    {
        ConnectCount++;
        if (FailConnectAt == ConnectCount && _failedConnections.Add(ConnectCount))
        {
            throw new InvalidOperationException("raw-device-error");
        }

        return Task.FromResult<ISshTransport>(new FakeSshTransport(this));
    }

    public Task<SshTransportOptions> GetConnectionOptionsAsync(
        int deviceId,
        CancellationToken cancellationToken = default) => Task.FromResult(Options);

    public Task<DeviceSshCredential> GetRequiredCredentialAsync(
        int deviceId,
        CancellationToken cancellationToken = default) => Task.FromResult(Credential);

    internal async Task<SshCommandResult> ExecuteAsync(string command, CancellationToken cancellationToken)
    {
        Commands.Add(command);
        if (BlockCommand?.Invoke(command) == true && !_blockStarted)
        {
            _blockStarted = true;
            BlockEntered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        if (FailCommand?.Invoke(command) == true)
        {
            return new SshCommandResult(1, "", "raw-device-error");
        }

        return new SshCommandResult(0, command == DropbearSshCommands.VerifyRoot ? "0\n" : "", "");
    }

    private sealed class FakeSshTransport(FakeDeviceSshConnections owner) : ISshTransport
    {
        public Task<SshCommandResult> ExecuteAsync(string command, CancellationToken cancellationToken = default) =>
            owner.ExecuteAsync(command, cancellationToken);

        public Task<ISshShellSession> OpenShellAsync(
            SshTerminalDimensions dimensions,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Hardening tests never open shells.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class SshHardeningTestFixture : IDisposable
{
    public static readonly string DevicePublicKey = CreatePublicKey(0x11);
    public static readonly string RecoveryPublicKey = CreatePublicKey(0x22);
    public static readonly SshHostKeyFingerprint HostKeyFingerprint =
        SshHostKeyFingerprint.FromPublicKey(Enumerable.Repeat((byte)0x33, 32).ToArray());

    private readonly SqliteConnection _connection;

    public SshHardeningTestFixture()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<OpenInformSqliteDbContext>()
            .UseSqlite(_connection)
            .Options;
        Db = new OpenInformSqliteDbContext(options);
        Db.Database.Migrate();

        User = new ControllerUser
        {
            Username = "security-admin",
            PasswordHash = "test-password-hash",
            Role = ControllerUserRoles.SecurityAdmin,
            CreatedAt = DateTime.UtcNow,
        };
        Device = new Device
        {
            MAC = "020000000001",
            Model = "TESTDROP",
            FirmwareVersion = "1.0.0",
            IpAddress = "192.0.2.20",
            State = DeviceState.Adopted,
            AdoptedAt = DateTime.UtcNow,
            Site = new Site { Name = "Synthetic test site" },
        };
        Credential = new DeviceSshCredential
        {
            Device = Device,
            Username = "admin",
            ProtectedPrivateKey = "protected-test-private-key",
            PublicKey = DevicePublicKey,
            HostKeyAlgorithm = "ssh-ed25519",
            HostKeySha256Fingerprint = HostKeyFingerprint.Value,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        Job = new SshHardeningJob
        {
            Device = Device,
            RequestedByUser = User,
            State = SshHardeningStates.Queued,
            CurrentStep = SshHardeningSteps.ValidateRequest,
            RecoveryPublicKey = RecoveryPublicKey,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        Db.ControllerUsers.Add(User);
        Db.Devices.Add(Device);
        Db.DeviceSshCredentials.Add(Credential);
        Db.SshHardeningJobs.Add(Job);
        Db.SaveChanges();

        Connections = new FakeDeviceSshConnections
        {
            Credential = Credential,
            Options = new SshTransportOptions
            {
                Host = Device.IpAddress,
                Username = Credential.Username,
                PrivateKeyPem = "unused-test-private-key",
                HostKeyAlgorithm = Credential.HostKeyAlgorithm,
                HostKeyFingerprint = HostKeyFingerprint,
            },
        };
        Bootstrap = new FakeSshBootstrapClient
        {
            Observation = new SshHostKeyObservation("ssh-ed25519", HostKeyFingerprint),
        };
        Adapter = new FakeDropbearSystemCfgAdapter();
        Resolver = new FakeSshProfileResolver(adapter: Adapter);
        Orchestrator = CreateOrchestrator(Resolver);
        Execution = new SshHardeningExecutionRequest
        {
            Password = "test-password",
            RecoveryPublicKey = RecoveryPublicKey,
            ControllerCidr = "192.0.2.10/32",
        };
    }

    public OpenInformSqliteDbContext Db { get; }
    public SqliteConnection Connection => _connection;
    public ControllerUser User { get; }
    public Device Device { get; }
    public DeviceSshCredential Credential { get; }
    public SshHardeningJob Job { get; }
    public FakeDeviceSshConnections Connections { get; }
    public FakeSshBootstrapClient Bootstrap { get; }
    public FakeDropbearSystemCfgAdapter Adapter { get; }
    public FakeSshProfileResolver Resolver { get; }
    public SshHardeningOrchestrator Orchestrator { get; }
    public SshHardeningExecutionRequest Execution { get; }

    public SshHardeningOrchestrator CreateOrchestrator(ISshHardeningProfileResolver resolver) =>
        new(Db, Connections, Bootstrap, resolver, NullLogger<SshHardeningOrchestrator>.Instance);

    public SshHardeningStartRequest NewStartRequest() => new()
    {
        Password = "test-password",
        RecoveryPublicKey = RecoveryPublicKey,
        ControllerCidr = "192.0.2.10/32",
    };

    public Task RunAsync(CancellationToken cancellationToken = default) =>
        Orchestrator.ExecuteAsync(Job.Id, Execution, cancellationToken);

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }

    private static string CreatePublicKey(byte fill)
    {
        const string algorithm = "ssh-ed25519";
        var blob = new byte[4 + algorithm.Length + 4 + 32];
        blob[3] = (byte)algorithm.Length;
        Encoding.ASCII.GetBytes(algorithm, blob.AsSpan(4));
        blob[4 + algorithm.Length + 3] = 32;
        blob.AsSpan(4 + algorithm.Length + 4).Fill(fill);
        return $"ssh-ed25519 {Convert.ToBase64String(blob)}";
    }
}
