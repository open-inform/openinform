namespace OpenInform.Unifi;

/// <summary>
/// Read-only view over the co-located UniFi application's device database.
/// The production implementation talks Mongo wire protocol to the bundled
/// loopback mongod; tests substitute a fake. Writes never go through this
/// interface (phase-6 hard rule: passive shadow only).
/// </summary>
public interface IUnifiNeighborDb
{
    Task<IReadOnlyList<UnifiNeighborDevice>> ListDevicesAsync(CancellationToken ct = default);

    Task<UnifiNeighborDevice?> FindByMacAsync(string mac, CancellationToken ct = default);
}
