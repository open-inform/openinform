namespace OpenInform.Unifi.Protect;

public enum ProtectInventoryObjectKind
{
    Gateway,
    Sensor,
}

public sealed record ProtectInventoryObject(
    string ExternalId,
    ProtectInventoryObjectKind Kind,
    string? DisplayName,
    string? Model,
    string? FirmwareVersion,
    string? Status);

/// <summary>
/// An observation of Protect-owned objects. The source remains authoritative;
/// this contract has no adoption, configuration, firmware, or alarm operations.
/// </summary>
public sealed record ProtectInventorySnapshot(
    string Source,
    DateTimeOffset ObservedAtUtc,
    bool IsSimulated,
    IReadOnlyList<ProtectInventoryObject> Objects,
    string? ApplicationVersion = null);

public interface IProtectInventorySource
{
    Task<ProtectInventorySnapshot> ReadSnapshotAsync(CancellationToken ct = default);
}
