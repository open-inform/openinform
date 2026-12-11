namespace OpenInform.Core.Config;

public static class MobileNetworkModes
{
    public const string Failover = "failover";
    public const string PrimaryInternet = "primary_internet";

    public static bool IsValid(string? mode) =>
        mode is Failover or PrimaryInternet;
}

public sealed record MobileBroadbandIntent
{
    public required string Mode { get; init; }
    public required string FailoverTunnelAddress { get; init; }
    public required string FailoverTunnelNetmask { get; init; }
    public required string Apn { get; init; }
    public string? Iccid { get; init; }
    public required string AuthType { get; init; }
    public required string PdpType { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public bool Roaming { get; init; }
}
