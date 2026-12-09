using OpenInform.Data.Entities;

namespace OpenInform.Server.Services.SshHardening;

public interface ISshHardeningDeviceProfile
{
    string Model { get; }
    string FirmwareVersion { get; }
    bool HardwareValidated { get; }
    string ValidationStatus { get; }
    IDropbearSystemCfgAdapter SystemCfg { get; }
}

public interface ISshHardeningProfileResolver
{
    ISshHardeningDeviceProfile? Find(Device device);
}

public sealed class DropbearSshBackup(IReadOnlyDictionary<string, string> commandOutputs)
{
    public IReadOnlyDictionary<string, string> CommandOutputs { get; } = commandOutputs;
}

public interface IDropbearSystemCfgAdapter
{
    bool PersistenceValidated { get; }
    string BackupCommand { get; }
    IReadOnlyDictionary<string, string> IntendedSettings(bool hardened);
    IReadOnlyList<string> BuildPersistenceCommands(bool hardened);
    IReadOnlyList<string> BuildDaemonCommands(bool hardened);
    IReadOnlyList<string> BuildRollbackCommands(DropbearSshBackup backup);
}

public sealed class DropbearSystemCfgAdapter : IDropbearSystemCfgAdapter
{
    public bool PersistenceValidated => false;

    public string BackupCommand => "grep -E '^sshd\\.' /tmp/system.cfg || true";

    public IReadOnlyDictionary<string, string> IntendedSettings(bool hardened) =>
        new Dictionary<string, string>
        {
            ["sshd.status"] = "enabled",
            ["sshd.auth.passwd"] = hardened ? "disabled" : "enabled",
        };

    public IReadOnlyList<string> BuildPersistenceCommands(bool hardened) =>
        throw new InvalidOperationException("Dropbear persistence commands require hardware validation.");

    public IReadOnlyList<string> BuildDaemonCommands(bool hardened) =>
        throw new InvalidOperationException("Dropbear daemon reload commands require hardware validation.");

    public IReadOnlyList<string> BuildRollbackCommands(DropbearSshBackup backup) =>
        throw new InvalidOperationException("Dropbear rollback commands require hardware validation.");
}

public sealed class DropbearSshDeviceProfile(
    string model,
    string firmwareVersion,
    bool hardwareValidated,
    string validationStatus,
    IDropbearSystemCfgAdapter systemCfg) : ISshHardeningDeviceProfile
{
    public string Model { get; } = model;
    public string FirmwareVersion { get; } = firmwareVersion;
    public bool HardwareValidated { get; } = hardwareValidated;
    public string ValidationStatus { get; } = validationStatus;
    public IDropbearSystemCfgAdapter SystemCfg { get; } = systemCfg;
}

public sealed class DropbearSshProfileResolver : ISshHardeningProfileResolver
{
    public const string CandidateModel = "U5GMAXO";
    public const string CandidateFirmware = "8.0.4.19980";

    public ISshHardeningDeviceProfile? Find(Device device)
    {
        if (!string.Equals(device.Model, CandidateModel, StringComparison.Ordinal) ||
            !string.Equals(device.FirmwareVersion, CandidateFirmware, StringComparison.Ordinal))
        {
            return null;
        }

        return new DropbearSshDeviceProfile(
            CandidateModel,
            CandidateFirmware,
            hardwareValidated: false,
            "Key installation, fresh key-only recovery, authorized-key rollback, and daemon reload are hardware-validated; firewall ordering, flash/reboot persistence, password disabling, and reboot recovery still require hardware validation.",
            new DropbearSystemCfgAdapter());
    }
}
