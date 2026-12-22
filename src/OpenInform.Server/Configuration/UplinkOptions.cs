namespace OpenInform.Server.Configuration;

public sealed class UplinkOptions
{
    public const string SectionName = "Uplink";

    public int ReplayWindowSeconds { get; set; } = 300;
    public int RollbackTimeoutSeconds { get; set; } = 600;
}
