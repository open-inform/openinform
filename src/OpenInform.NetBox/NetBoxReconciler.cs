using System.Net;
using System.Text.Json.Nodes;
using OpenInform.Data.Entities;

namespace OpenInform.NetBox;

/// <summary>
/// Mirrors a <see cref="NetBoxSnapshot"/> into NetBox. Owns only objects
/// tagged "openinform-managed"; everything else is foreign and untouched.
/// Stateless: identity travels on the NetBox objects as cf_openinform_id.
/// See docs/netbox-integration.md.
/// </summary>
public sealed class NetBoxReconciler
{
    public const string ManagedTagSlug = "openinform-managed";
    public const string OpenInformIdField = "openinform_id";

    // Collections mirrored fully (upsert + stale sweep), with the custom
    // field object type used when creating openinform_id.
    private static readonly (string Collection, string ObjectType)[] Mirrored =
    [
        ("dcim/sites", "dcim.site"),
        ("dcim/devices", "dcim.device"),
        ("ipam/ip-addresses", "ipam.ipaddress"),
        ("ipam/vlan-groups", "ipam.vlangroup"),
        ("ipam/vlans", "ipam.vlan"),
        ("ipam/prefixes", "ipam.prefix"),
        ("wireless/wireless-lans", "wireless.wirelesslan"),
    ];

    private readonly INetBoxApi _api;
    private int _tagId;
    private readonly Dictionary<string, int> _sharedIds = new(StringComparer.OrdinalIgnoreCase);

    public NetBoxReconciler(INetBoxApi api)
    {
        _api = api;
    }

    public sealed record Stats(int Created, int Updated, int Deleted, int Unchanged);

    public async Task<Stats> ReconcileAsync(NetBoxSnapshot snapshot, CancellationToken ct)
    {
        var stats = new StatsBuilder();
        _tagId = await EnsureTagAsync(ct);
        await EnsureCustomFieldAsync(ct);

        var desired = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (collection, _) in Mirrored)
            desired[collection] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var site in snapshot.Sites)
        {
            var siteKey = $"site:{site.Id}";
            var siteId = await UpsertAsync("dcim/sites", siteKey, new JsonObject
            {
                ["name"] = site.Name,
                ["slug"] = Slug(site.Name),
                ["status"] = "active",
                ["description"] = site.Description ?? "",
            }, desired, stats, ct);

            var groupKey = $"vlangroup:{site.Id}";
            var groupId = await UpsertAsync("ipam/vlan-groups", groupKey, new JsonObject
            {
                ["name"] = site.Name,
                ["slug"] = "site-" + Slug(site.Name),
                ["scope_type"] = "dcim.site",
                ["scope_id"] = siteId,
            }, desired, stats, ct);

            var vlanIdsByVid = new Dictionary<int, int>();
            foreach (var vlan in site.Vlans)
            {
                var vlanKey = $"vlan:{site.Id}:{vlan.VlanId}";
                vlanIdsByVid[vlan.VlanId] = await UpsertAsync("ipam/vlans", vlanKey, new JsonObject
                {
                    ["vid"] = vlan.VlanId,
                    ["name"] = vlan.Name,
                    ["group"] = groupId,
                    ["status"] = "active",
                    ["description"] = vlan.Purpose ?? "",
                }, desired, stats, ct);

                if (IPNetwork.TryParse(vlan.Subnet ?? "", out var prefix))
                {
                    await UpsertAsync("ipam/prefixes", $"prefix:{site.Id}:{vlan.VlanId}", new JsonObject
                    {
                        ["prefix"] = prefix.ToString(),
                        ["vlan"] = vlanIdsByVid[vlan.VlanId],
                        ["status"] = "active",
                        ["description"] = vlan.Name,
                    }, desired, stats, ct);
                }
            }

            foreach (var device in site.Devices)
            {
                var deviceKey = $"device:{device.Mac}";
                var deviceId = await UpsertAsync("dcim/devices", deviceKey, new JsonObject
                {
                    ["name"] = device.Name ?? device.ModelDisplay ?? device.Model ?? device.Mac,
                    ["device_type"] = await EnsureDeviceTypeAsync(device.Model, ct),
                    ["role"] = await EnsureRoleAsync(RoleFor(device.Model), ct),
                    ["site"] = siteId,
                    ["status"] = StatusFor(device.State),
                    ["description"] = DescriptionFor(device),
                }, desired, stats, ct);

                if (IPAddress.TryParse(device.Ip ?? "", out var ip))
                {
                    var mask = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32;
                    await UpsertAsync("ipam/ip-addresses", $"ip:{device.Mac}", new JsonObject
                    {
                        ["address"] = $"{ip}/{mask}",
                        ["status"] = "active",
                        ["dns_name"] = device.Name ?? "",
                        ["description"] = $"openinform device {device.Mac} (netbox device id {deviceId})",
                    }, desired, stats, ct);
                }
            }

            foreach (var ssid in site.Ssids)
            {
                var payload = new JsonObject
                {
                    ["ssid"] = ssid.Ssid,
                    ["status"] = ssid.Enabled ? "active" : "disabled",
                    ["auth_type"] = AuthTypeFor(ssid.Security),
                    // NetBox 4.7 auth_type collapses WPA versions (open/wep/
                    // wpa-personal/wpa-enterprise); the exact version rides
                    // in the description.
                    ["description"] = DescriptionFor(ssid),
                };
                if (ssid.VlanId is { } vid && vlanIdsByVid.TryGetValue(vid, out var vlanId))
                    payload["vlan"] = vlanId;
                await UpsertAsync("wireless/wireless-lans", $"ssid:{site.Id}:{ssid.Ssid}", payload, desired, stats, ct);
            }
        }

        // Reverse order: children (devices, IPs, VLANs, SSIDs) before the
        // sites/groups they depend on, or NetBox 409s on the parents.
        foreach (var (collection, _) in Mirrored.Reverse())
            await SweepAsync(collection, desired[collection], stats, ct);

        return stats.Build();
    }

    // --- ownership primitives ---------------------------------------------

    private async Task<int> EnsureTagAsync(CancellationToken ct)
    {
        var existing = await _api.FirstOrDefaultAsync("extras/tags", $"slug={ManagedTagSlug}", ct);
        if (existing is not null)
            return existing["id"]!.GetValue<int>();
        var created = await _api.CreateAsync("extras/tags", new JsonObject
        {
            ["name"] = ManagedTagSlug,
            ["slug"] = ManagedTagSlug,
            ["color"] = "9e9e9e",
        }, ct);
        return created["id"]!.GetValue<int>();
    }

    private async Task EnsureCustomFieldAsync(CancellationToken ct)
    {
        var existing = await _api.FirstOrDefaultAsync("extras/custom-fields", $"name={OpenInformIdField}", ct);
        if (existing is not null)
            return;
        await _api.CreateAsync("extras/custom-fields", new JsonObject
        {
            ["name"] = OpenInformIdField,
            ["type"] = "text",
            ["description"] = "Stable openinform source key; managed by the openinform NetBox sync.",
            ["object_types"] = new JsonArray(Mirrored.Select(m => (JsonNode)m.ObjectType).ToArray()),
        }, ct);
    }

    // Shared, non-mirrored objects (manufacturer, device types, roles):
    // created on demand, keyed by slug, tagged but never swept.
    private async Task<int> EnsureSharedAsync(string collection, string slug, JsonObject payload, CancellationToken ct)
    {
        if (_sharedIds.TryGetValue($"{collection}/{slug}", out var cached))
            return cached;
        var existing = await _api.FirstOrDefaultAsync(collection, $"slug={slug}", ct);
        var id = existing?["id"]!.GetValue<int>()
            ?? (await _api.CreateAsync(collection, payload, ct))["id"]!.GetValue<int>();
        _sharedIds[$"{collection}/{slug}"] = id;
        return id;
    }

    private async Task<int> EnsureDeviceTypeAsync(string? model, CancellationToken ct)
    {
        var manufacturerId = await EnsureSharedAsync("dcim/manufacturers", "ubiquiti", new JsonObject
        {
            ["name"] = "Ubiquiti",
            ["slug"] = "ubiquiti",
        }, ct);

        var m = string.IsNullOrWhiteSpace(model) ? "unknown" : model;
        return await EnsureSharedAsync("dcim/device-types", Slug(m), new JsonObject
        {
            ["manufacturer"] = manufacturerId,
            ["model"] = m,
            ["slug"] = Slug(m),
        }, ct);
    }

    private Task<int> EnsureRoleAsync(string role, CancellationToken ct)
        => EnsureSharedAsync("dcim/device-roles", Slug(role), new JsonObject
        {
            ["name"] = role,
            ["slug"] = Slug(role),
            ["color"] = "2196f3",
        }, ct);

    // --- upsert + sweep ----------------------------------------------------

    private async Task<int> UpsertAsync(
        string collection,
        string openinformId,
        JsonObject payload,
        Dictionary<string, HashSet<string>> desired,
        StatsBuilder stats,
        CancellationToken ct)
    {
        desired[collection].Add(openinformId);
        payload["custom_fields"] = new JsonObject { [OpenInformIdField] = openinformId };
        payload["tags"] = new JsonArray(_tagId);

        var existing = await _api.FirstOrDefaultAsync(
            collection, $"cf_{OpenInformIdField}={Uri.EscapeDataString(openinformId)}", ct);

        if (existing is null)
        {
            var created = await _api.CreateAsync(collection, payload, ct);
            stats.Created++;
            return created["id"]!.GetValue<int>();
        }

        var id = existing["id"]!.GetValue<int>();
        if (Drifted(existing, payload))
        {
            await _api.PatchAsync(collection, id, payload, ct);
            stats.Updated++;
        }
        else
        {
            stats.Unchanged++;
        }

        return id;
    }

    private async Task SweepAsync(string collection, HashSet<string> keep, StatsBuilder stats, CancellationToken ct)
    {
        foreach (var obj in await _api.ListAsync(collection, $"tag={ManagedTagSlug}", ct))
        {
            var key = obj["custom_fields"]?[OpenInformIdField]?.GetValue<string>();
            if (key is null || keep.Contains(key))
                continue;
            await _api.DeleteAsync(collection, obj["id"]!.GetValue<int>(), ct);
            stats.Deleted++;
        }
    }

    // NetBox GET responses nest relations ({"id":..}) and choice fields
    // ({"value":..,"label":..}); compare those against the flat ids/strings
    // we send, or every reconcile would see drift everywhere.
    private static bool Drifted(JsonObject existing, JsonObject payload)
    {
        foreach (var (key, value) in payload)
        {
            if (key is "custom_fields" or "tags")
                continue;

            var current = existing[key];
            if (current is JsonObject nested)
            {
                if (nested["id"] is not null)
                    current = nested["id"];
                else if (nested["value"] is not null)
                    current = nested["value"];
            }

            if (!JsonNode.DeepEquals(current, value))
                return true;
        }

        return false;
    }

    // --- mappings ------------------------------------------------------------

    public static string RoleFor(string? model)
    {
        var m = (model ?? "").ToUpperInvariant();
        if (m.StartsWith("USW", StringComparison.Ordinal))
            return "Switch";
        if (m.StartsWith("UAP", StringComparison.Ordinal) || m.StartsWith("U6", StringComparison.Ordinal)
            || m.StartsWith("U7", StringComparison.Ordinal) || m.StartsWith("U8", StringComparison.Ordinal))
            return "Access Point";
        return "Network Device";
    }

    public static string StatusFor(DeviceState state) => state switch
    {
        DeviceState.Adopted => "active",
        DeviceState.Disconnected => "offline",
        _ => "planned",
    };

    public static string AuthTypeFor(WifiSecurity security) => security switch
    {
        WifiSecurity.Open => "open",
        _ => "wpa-personal",
    };

    private static string DescriptionFor(SsidSnapshot s)
    {
        var security = s.Security switch
        {
            WifiSecurity.Open => "open",
            WifiSecurity.Wpa3 => "wpa3-personal",
            _ => "wpa2-personal",
        };
        return security + (s.Bands is null ? "" : $" | bands: {s.Bands}");
    }

    private static string DescriptionFor(DeviceSnapshot d)
        => $"MAC {d.Mac}" + (d.Firmware is null ? "" : $" | fw {d.Firmware}");

    public static string Slug(string name)
    {
        var chars = name.ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var slug = new string(chars);
        while (slug.Contains("--", StringComparison.Ordinal))
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        return slug.Trim('-');
    }

    private sealed class StatsBuilder
    {
        public int Created;
        public int Updated;
        public int Deleted;
        public int Unchanged;
        public Stats Build() => new(Created, Updated, Deleted, Unchanged);
    }
}
