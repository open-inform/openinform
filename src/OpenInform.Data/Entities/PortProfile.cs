namespace OpenInform.Data.Entities;

public class PortProfile
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public Site? Site { get; set; }

    public string Name { get; set; } = "";
    public int NativeVlanId { get; set; }

    // JSON arrays of VLAN ids, e.g. "[10,20,30]".
    public string TaggedVlanIds { get; set; } = "[]";
    public string ExcludedVlanIds { get; set; } = "[]";

    public bool? OmitVlanMembership { get; set; }
    public string? PoeMode { get; set; }
    public bool? Enabled { get; set; }
    public bool? Autoneg { get; set; }
    public int? SpeedMbps { get; set; }
    public bool? Duplex { get; set; }
    public bool? Isolation { get; set; }
    public bool? Keepalive { get; set; }
    public bool? StpPortMode { get; set; }
    public bool? LldpMedEnabled { get; set; }
    public bool? LldpMedTopologyNotify { get; set; }
    public bool? PortSecurity { get; set; }
    public string? OpMode { get; set; }
    public int? MirrorPort { get; set; }
}
