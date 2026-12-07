namespace OpenInform.Data.Entities;

public class PortProfile
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public Site? Site { get; set; }

    public string Name { get; set; } = "";
    public int NativeVlanId { get; set; }

    // JSON array of tagged VLAN ids, e.g. "[10,20,30]".
    public string TaggedVlanIds { get; set; } = "[]";

    public string? PoeMode { get; set; }
}
