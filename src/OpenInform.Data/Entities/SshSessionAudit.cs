namespace OpenInform.Data.Entities;

// Metadata only. Terminal input, output, and recordings are deliberately excluded.
public class SshSessionAudit
{
    public long Id { get; set; }

    public int? UserId { get; set; }
    public ControllerUser? User { get; set; }
    public string Username { get; set; } = "";

    public int? DeviceId { get; set; }
    public Device? Device { get; set; }
    public string DeviceIdentity { get; set; } = "";
    public string DeviceMAC { get; set; } = "";

    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string Outcome { get; set; } = "";
    public string? FailureReason { get; set; }
    public string SourceAddress { get; set; } = "";
    public string HostKeySha256Fingerprint { get; set; } = "";
    public string Reason { get; set; } = "";
}
