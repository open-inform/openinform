namespace OpenInform.Data.Entities;

public class DeviceUplink
{
    public int Id { get; set; }
    public int DeviceId { get; set; }
    public Device? Device { get; set; }
    public Guid BoxId { get; set; }
    public UplinkBox? Box { get; set; }

    public string InterfaceName { get; set; } = "";
    public string DesiredMode { get; set; } = "";
    public string? AcknowledgedMode { get; set; }

    public string FailoverTunnelAddress { get; set; } = "";
    public string FailoverTunnelNetmask { get; set; } = "";
    public string? InformUrl { get; set; }
    public string? RecoveryInformUrl { get; set; }
    public string? PendingInformUrl { get; set; }

    public long LastGeneration { get; set; }
    public string? LeaseAddress { get; set; }
    public int? LeasePrefixLength { get; set; }
    public string? LeaseGateway { get; set; }
    public string? LeaseEvent { get; set; }
    public string? LastEventBodySha256 { get; set; }

    public bool RollbackRequired { get; set; }
    public bool RollbackAwaitingPriorAck { get; set; }
    public long? RollbackGeneration { get; set; }
    public string? RollbackReason { get; set; }
    public string RollbackState { get; set; } = "";
    public string? RollbackLastError { get; set; }
    public DateTime? RollbackRequestedAt { get; set; }
    public DateTime? RollbackAcknowledgedAt { get; set; }

    public string Apn { get; set; } = "";
    public string? Iccid { get; set; }
    public string AuthType { get; set; } = "";
    public string PdpType { get; set; } = "";
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool Roaming { get; set; }

    public DateTime UpdatedAt { get; set; }
}
