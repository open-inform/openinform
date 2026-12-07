namespace OpenInform.Core.Adoption;

/// <summary>
/// What the site/controller wants the device to run with: the endpoints and
/// settings carried in mgmt_cfg.
/// </summary>
public sealed record SiteIntent
{
    /// <summary>STUN server for NAT handling.</summary>
    public string? StunUrl { get; init; }

    public string? MgmtUrl { get; init; }

    /// <summary>Override: where the device must inform from now on.</summary>
    public string? InformUrl { get; init; }

    public string? SelfrunGuestMode { get; init; }

    public bool? LedEnabled { get; init; }

    /// <summary>UDM devices only.</summary>
    public bool? IsSetupCompleted { get; init; }
}
