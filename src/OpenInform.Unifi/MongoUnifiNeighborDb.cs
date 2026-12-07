using OpenInform.Unifi.Mongo;

namespace OpenInform.Unifi;

/// <summary>
/// IUnifiNeighborDb over the bundled mongod (loopback, no auth, db "ace").
/// Field names per the live 10.6.106 documents (see
/// docs/neighbor-migration.md); every field is treated as optional.
/// </summary>
public sealed class MongoUnifiNeighborDb(MongoWireClient client) : IUnifiNeighborDb
{
    public async Task<IReadOnlyList<UnifiNeighborDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        var docs = await client.FindAsync("device", new Dictionary<string, object?>(), ct: ct);
        return docs.Select(Map).ToList();
    }

    public async Task<UnifiNeighborDevice?> FindByMacAsync(string mac, CancellationToken ct = default)
    {
        var docs = await client.FindAsync("device",
            new Dictionary<string, object?> { ["mac"] = mac.ToLowerInvariant() }, limit: 1, ct: ct);
        return docs.Count == 0 ? null : Map(docs[0]);
    }

    private static UnifiNeighborDevice Map(Dictionary<string, object?> doc) => new(
        Mac: GetString(doc, "mac") ?? "",
        Name: GetString(doc, "name"),
        Model: GetString(doc, "model"),
        ModelDisplay: GetString(doc, "model_display"),
        Ip: GetString(doc, "ip"),
        FirmwareVersion: GetString(doc, "version"),
        Adopted: doc.GetValueOrDefault("adopted") is true,
        LastSeen: ToDateTime(doc.GetValueOrDefault("last_seen")),
        InformUrl: GetString(doc, "inform_url"),
        CfgVersion: GetString(doc, "cfgversion"),
        AuthkeyHex: GetString(doc, "x_authkey"),
        InformIp: GetString(doc, "inform_ip"));

    private static string? GetString(Dictionary<string, object?> doc, string key)
        => doc.GetValueOrDefault(key) as string;

    /// <summary>last_seen is unix seconds (int or long depending on the driver that wrote it).</summary>
    private static DateTime? ToDateTime(object? value) => value switch
    {
        int i => DateTimeOffset.FromUnixTimeSeconds(i).UtcDateTime,
        long l => DateTimeOffset.FromUnixTimeSeconds(l).UtcDateTime,
        DateTime dt => dt,
        _ => null,
    };
}
