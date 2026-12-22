using OpenInform.Unifi.Protect;

namespace OpenInform.Server.Services;

public sealed record ProtectCompanionInventoryState(
    ProtectInventorySnapshot? Snapshot,
    DateTimeOffset? LastAttemptUtc,
    DateTimeOffset? LastSuccessUtc,
    string? LastError);

public sealed class ProtectCompanionSnapshotStore
{
    private readonly object _sync = new();
    private ProtectCompanionInventoryState _state = new(null, null, null, null);

    public ProtectCompanionInventoryState Read()
    {
        lock (_sync)
            return _state;
    }

    public void RecordSuccess(ProtectInventorySnapshot snapshot, DateTimeOffset attemptedAtUtc)
    {
        lock (_sync)
            _state = new ProtectCompanionInventoryState(snapshot, attemptedAtUtc, attemptedAtUtc, null);
    }

    public void RecordFailure(DateTimeOffset attemptedAtUtc)
    {
        lock (_sync)
        {
            _state = _state with
            {
                LastAttemptUtc = attemptedAtUtc,
                LastError = "The latest Protect inventory refresh failed.",
            };
        }
    }
}
