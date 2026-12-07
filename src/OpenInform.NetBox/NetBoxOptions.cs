namespace OpenInform.NetBox;

/// <summary>Config section "NetBox"; see docs/netbox-integration.md.</summary>
public sealed class NetBoxOptions
{
    public const string SectionName = "NetBox";

    /// <summary>Master switch; when false the sync service stays idle.</summary>
    public bool Enabled { get; set; }

    /// <summary>Base URL of the NetBox instance, e.g. https://netbox.example.com.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>API token (40-char v1 or nbt.* v2). Never commit a real value.</summary>
    public string Token { get; set; } = "";

    /// <summary>Accept self-signed certs (test instances). Keep false in production.</summary>
    public bool TlsSkipVerify { get; set; }

    /// <summary>Full reconcile period; push-on-change triggers run sooner.</summary>
    public int ReconcileIntervalMinutes { get; set; } = 15;
}
