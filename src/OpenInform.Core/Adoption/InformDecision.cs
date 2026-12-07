namespace OpenInform.Core.Adoption;

/// <summary>
/// What the controller answers to an inform. The "_type" field on the wire
/// (docs/protocol/06-config-push.md). Transport-agnostic.
/// </summary>
public abstract record InformDecision
{
    private InformDecision() { }

    /// <summary>Nothing to do; inform again in <paramref name="Interval"/> seconds.</summary>
    public sealed record Noop(int Interval) : InformDecision;

    /// <summary>
    /// Config push: adopt (mgmt_cfg only) or full provisioning (with
    /// <paramref name="SystemCfgJson"/>). <paramref name="CfgTimeout"/> is the
    /// 300 s test-and-commit window for devices that support it.
    /// </summary>
    public sealed record SetParam(
        string CfgVersion,
        string MgmtCfg,
        string? SystemCfgJson = null,
        int? CfgTimeout = null,
        // The separate fastapply "switchport" section (doc 11). Its wire
        // field name is not captured - provisional.
        string? SwitchportCfgJson = null) : InformDecision;

    /// <summary>Device record was deleted; the device wipes controller config.</summary>
    public sealed record SetDefault() : InformDecision;

    /// <summary>
    /// Firmware upgrade trigger (docs/firmware-upgrades.md): the device GETs
    /// <paramref name="Url"/>, verifies it (md5sum/sha256sum when present) and
    /// reports progress via inform_as_notif payloads on later informs.
    /// </summary>
    public sealed record Upgrade(
        string Version,
        string Url,
        string? Md5Sum = null,
        string? Sha256Sum = null) : InformDecision;

    /// <summary>
    /// Reject the inform with an HTTP status and no body: 404 unknown and not
    /// adoptable, 503 controller busy.
    /// </summary>
    public sealed record Reject(int HttpStatus, string Reason) : InformDecision;
}
