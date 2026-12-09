namespace OpenInform.Data.Entities;

public class SshHardeningJob
{
    public int Id { get; set; }
    public int DeviceId { get; set; }
    public Device? Device { get; set; }
    public int RequestedByUserId { get; set; }
    public ControllerUser? RequestedByUser { get; set; }

    public string State { get; set; } = "";
    public string CurrentStep { get; set; } = "";

    // A safe, user-facing summary; never command output or credentials.
    public string? FailureReason { get; set; }
    public string RecoveryPublicKey { get; set; } = "";
    public int Attempt { get; set; } = 1;

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}
