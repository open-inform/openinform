using System.Text.Json;
using OpenInform.Core.Config;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Services;

public static class PortIntentMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static PortIntent ToIntent(PortProfile profile) => new()
    {
        NativeVlanId = profile.NativeVlanId,
        TaggedVlanIds = ParseVlanIds(profile.TaggedVlanIds),
        ExcludedVlanIds = ParseVlanIds(profile.ExcludedVlanIds) is { Count: > 0 } excluded ? excluded : null,
        OmitVlanMembership = profile.OmitVlanMembership,
        PoeMode = profile.PoeMode,
        Enabled = profile.Enabled,
        Autoneg = profile.Autoneg,
        SpeedMbps = profile.SpeedMbps,
        Duplex = profile.Duplex,
        Isolation = profile.Isolation,
        Keepalive = profile.Keepalive,
        StpPortMode = profile.StpPortMode,
        LldpMedEnabled = profile.LldpMedEnabled,
        LldpMedTopologyNotify = profile.LldpMedTopologyNotify,
        PortSecurity = profile.PortSecurity,
        OpMode = profile.OpMode,
        MirrorPort = profile.MirrorPort,
    };

    public static void Apply(PortProfile profile, PortIntent intent)
    {
        profile.NativeVlanId = intent.NativeVlanId ?? 1;
        profile.TaggedVlanIds = SerializeVlanIds(intent.TaggedVlanIds);
        profile.ExcludedVlanIds = SerializeVlanIds(intent.ExcludedVlanIds);
        profile.OmitVlanMembership = intent.OmitVlanMembership;
        profile.PoeMode = intent.PoeMode;
        profile.Enabled = intent.Enabled;
        profile.Autoneg = intent.Autoneg;
        profile.SpeedMbps = intent.SpeedMbps;
        profile.Duplex = intent.Duplex;
        profile.Isolation = intent.Isolation;
        profile.Keepalive = intent.Keepalive;
        profile.StpPortMode = intent.StpPortMode;
        profile.LldpMedEnabled = intent.LldpMedEnabled;
        profile.LldpMedTopologyNotify = intent.LldpMedTopologyNotify;
        profile.PortSecurity = intent.PortSecurity;
        profile.OpMode = intent.OpMode;
        profile.MirrorPort = intent.MirrorPort;
    }

    public static string SerializeOverrides(IEnumerable<DevicePortOverride> overrides) =>
        JsonSerializer.Serialize(overrides, JsonOptions);

    public static IReadOnlyList<DevicePortOverride> ParseOverrides(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<DevicePortOverride>>(json, JsonOptions) ?? [];

    public static IReadOnlyList<int> ParseVlanIds(string json) =>
        JsonSerializer.Deserialize<List<int>>(json, JsonOptions) ?? [];

    private static string SerializeVlanIds(IEnumerable<int>? ids) =>
        JsonSerializer.Serialize(ids ?? [], JsonOptions);
}
