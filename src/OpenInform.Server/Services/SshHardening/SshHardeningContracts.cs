using OpenInform.Data.Entities;

namespace OpenInform.Server.Services.SshHardening;

public static class SshHardeningStates
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Canceling = "Canceling";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Canceled = "Canceled";

    public static readonly string[] Active = [Queued, Running, Canceling];

    public static bool IsActive(string state) => Active.Contains(state);
}

public static class SshHardeningSteps
{
    public const string ValidateRequest = "ValidateRequest";
    public const string VerifyPasswordAccess = "VerifyPasswordAccess";
    public const string BackupConfiguration = "BackupConfiguration";
    public const string InstallDeviceKey = "InstallDeviceKey";
    public const string VerifyDeviceKey = "VerifyDeviceKey";
    public const string InstallRecoveryKey = "InstallRecoveryKey";
    public const string RestrictFirewall = "RestrictFirewall";
    public const string VerifyRestrictedAccess = "VerifyRestrictedAccess";
    public const string DisablePasswordAndForwarding = "DisablePasswordAndForwarding";
    public const string PersistHardening = "PersistHardening";
    public const string VerifyHardenedAccess = "VerifyHardenedAccess";

    public static readonly IReadOnlyList<string> Ordered =
    [
        ValidateRequest,
        VerifyPasswordAccess,
        BackupConfiguration,
        InstallDeviceKey,
        VerifyDeviceKey,
        InstallRecoveryKey,
        RestrictFirewall,
        VerifyRestrictedAccess,
        DisablePasswordAndForwarding,
        PersistHardening,
        VerifyHardenedAccess,
    ];

    public static bool ReachedFirewallRestriction(string step)
    {
        var steps = Ordered.ToArray();
        var stepIndex = Array.IndexOf(steps, step);
        return stepIndex >= Array.IndexOf(steps, RestrictFirewall);
    }
}

public sealed class SshHardeningStartRequest
{
    public string? Password { get; set; }
    public string? RecoveryPublicKey { get; set; }
    public string? ControllerCidr { get; set; }
}

public sealed record SshHardeningJobView(
    int Id,
    string DeviceMac,
    string State,
    string CurrentStep,
    string? FailureReason,
    int Attempt,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt)
{
    public static SshHardeningJobView From(SshHardeningJob job, string deviceMac) =>
        new(
            job.Id,
            deviceMac,
            job.State,
            job.CurrentStep,
            job.FailureReason,
            job.Attempt,
            job.CreatedAt,
            job.UpdatedAt,
            job.StartedAt,
            job.CompletedAt);
}

public sealed record SshHardeningPlan(
    string Model,
    string FirmwareVersion,
    string ControllerCidr,
    bool HardwareValidated,
    bool PersistenceValidated,
    IReadOnlyList<string> Steps);

public sealed class SshHardeningRequestException(string message, int statusCode = 422) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

internal sealed class SshHardeningExecutionRequest
{
    public string? Password { get; set; }
    public required string RecoveryPublicKey { get; init; }
    public required string ControllerCidr { get; init; }
}

public interface ISshHardeningJobs
{
    Task<SshHardeningJobView> StartAsync(
        string mac,
        int requestedByUserId,
        SshHardeningStartRequest request,
        CancellationToken cancellationToken = default);

    Task<SshHardeningJobView> CancelAsync(string mac, CancellationToken cancellationToken = default);
}
