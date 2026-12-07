namespace OpenInform.Data.Entities;

public class Network
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public Site? Site { get; set; }

    public string Name { get; set; } = "";
    public int VlanId { get; set; }
    public string? Subnet { get; set; }
    public string? Purpose { get; set; }
}
