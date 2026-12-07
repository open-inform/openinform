namespace OpenInform.Core.Adoption;

/// <summary>
/// Controller-side adoption state of a device record
/// (docs/protocol/05-adoption.md).
/// </summary>
public enum AdoptionState
{
    /// <summary>Record created from a first inform; awaiting an admin Adopt.</summary>
    Pending,

    /// <summary>Default-key inform rejected; admin must click Adopt (HTTP 404 path).</summary>
    InformError,

    /// <summary>Admin clicked Adopt; a 120 s window is open for the next default-key inform.</summary>
    Adopting,

    /// <summary>Device re-informed with its per-device authkey; managed.</summary>
    Adopted,
}
