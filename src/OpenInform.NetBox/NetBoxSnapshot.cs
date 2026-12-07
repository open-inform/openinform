using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.NetBox;

/// <summary>
/// Point-in-time copy of everything the sync mirrors, loaded from the
/// OpenInform DB. Decoupled from the entities so the reconciler is testable
/// without a database.
/// </summary>
public sealed record NetBoxSnapshot(List<SiteSnapshot> Sites);

public sealed record SiteSnapshot(
    int Id,
    string Name,
    string? Description,
    List<DeviceSnapshot> Devices,
    List<VlanSnapshot> Vlans,
    List<SsidSnapshot> Ssids);

public sealed record DeviceSnapshot(
    string Mac,
    string? Name,
    string? Model,
    string? ModelDisplay,
    string? Firmware,
    string? Ip,
    DeviceState State);

public sealed record VlanSnapshot(int VlanId, string Name, string? Subnet, string? Purpose);

public sealed record SsidSnapshot(string Ssid, WifiSecurity Security, int? VlanId, bool Enabled, string? Bands);

public static class NetBoxSnapshotLoader
{
    public static async Task<NetBoxSnapshot> LoadAsync(OpenInformDbContext db, CancellationToken ct)
    {
        var sites = await db.Sites
            .AsNoTracking()
            .Include(s => s.Devices)
            .Include(s => s.Networks)
            .Include(s => s.WifiNetworks)
            .ToListAsync(ct);

        return new NetBoxSnapshot(sites.Select(s => new SiteSnapshot(
            s.Id,
            s.Name,
            s.Description,
            s.Devices.Select(d => new DeviceSnapshot(
                d.MAC, d.Name, d.Model, d.ModelDisplay, d.FirmwareVersion, d.IpAddress, d.State)).ToList(),
            s.Networks.Select(n => new VlanSnapshot(n.VlanId, n.Name, n.Subnet, n.Purpose)).ToList(),
            s.WifiNetworks.Select(w => new SsidSnapshot(w.Ssid, w.Security, w.VlanId, w.Enabled, w.Bands)).ToList()
        )).ToList());
    }
}
