namespace OpenInform.Server.Configuration;

/// <summary>
/// The co-located reference controller (the "neighbor"): read-only
/// device shadow from its bundled loopback mongod plus per-device moves
/// (docs/neighbor-migration.md, safe parallel patterns). Bound from
/// the "UnifiNeighbor" configuration section. Disabled by default; only
/// meaningful on a box that also runs the unifi extras.
/// </summary>
public sealed class UnifiNeighborOptions
{
    public const string SectionName = "UnifiNeighbor";

    public bool Enabled { get; set; }

    /// <summary>The bundled mongod is loopback-only without auth.</summary>
    public string MongoHost { get; set; } = "127.0.0.1";

    public int MongoPort { get; set; } = 27117;

    public string Database { get; set; } = "ace";

    /// <summary>
    /// The neighbor's inform URL, used as the target of a "move to UniFi"
    /// (release-with-target). When null it is derived from our own
    /// InformUrl by replacing the port with 8080 (the unifi extras' fixed
    /// inform port on the same box).
    /// </summary>
    public string? InformUrl { get; set; }

    /// <summary>The neighbor's session API (self-signed cert by design).</summary>
    public string ApiBaseUrl { get; set; } = "https://127.0.0.1:8443";

    /// <summary>The site devmgr commands are issued against.</summary>
    public string Site { get; set; } = "default";

    /// <summary>
    /// Admin credentials for the neighbor controller. When set, Move-here
    /// also repoints the device via devmgr "migrate" - no UniFi UI step.
    /// </summary>
    public string? AdminUser { get; set; }

    public string? AdminPassword { get; set; }
}
