using System.Text.Json;
using OpenInform.Core.Config;

namespace OpenInform.Server.Services;

public static class DeviceIntentMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<DeviceEtherlightColor>? ParseEtherlightColors(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<List<DeviceEtherlightColor>>(json, JsonOptions);

    public static string? SerializeEtherlightColors(IReadOnlyList<DeviceEtherlightColor>? colors) =>
        colors is null
            ? null
            : JsonSerializer.Serialize(colors.OrderBy(color => color.Slot).Select(color =>
                new DeviceEtherlightColor(color.Slot, color.Id, color.Code.ToLowerInvariant())), JsonOptions);
}
