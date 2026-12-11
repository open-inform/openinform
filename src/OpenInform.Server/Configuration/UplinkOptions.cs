namespace OpenInform.Server.Configuration;

public sealed class UplinkOptions
{
    public const string SectionName = "Uplink";

    public string HmacSecret { get; set; } = "";
    public int ReplayWindowSeconds { get; set; } = 300;
}
