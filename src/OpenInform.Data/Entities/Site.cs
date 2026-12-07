namespace OpenInform.Data.Entities;

public class Site
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    public List<Device> Devices { get; set; } = [];
    public List<Network> Networks { get; set; } = [];
    public List<WifiNetwork> WifiNetworks { get; set; } = [];
    public List<PortProfile> PortProfiles { get; set; } = [];
}
