namespace OpenInform.Core.Adoption;

/// <summary>
/// The fields of an incoming inform that drive the adoption state machine,
/// extracted from the decrypted JSON payload and the envelope/crypto layer.
/// </summary>
public sealed record IncomingInform
{
    /// <summary>True when the inform decrypted with the default (factory) authkey.</summary>
    public required bool UsedDefaultKey { get; init; }

    /// <summary>The authkey (32-hex) that successfully decrypted this inform.</summary>
    public required string AuthKeyUsed { get; init; }

    /// <summary>The cfgversion the device reports as currently applied, if any.</summary>
    public string? ReportedCfgVersion { get; init; }
}
