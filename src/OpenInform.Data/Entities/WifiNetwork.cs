namespace OpenInform.Data.Entities;

public class WifiNetwork
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public Site? Site { get; set; }

    public string Ssid { get; set; } = "";
    public WifiSecurity Security { get; set; } = WifiSecurity.Wpa2;
    public string? Passphrase { get; set; }
    public int? VlanId { get; set; }
    public bool Enabled { get; set; } = true;

    // Comma-separated band list, e.g. "2g,5g".
    public string? Bands { get; set; }
}
