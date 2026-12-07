using System.Collections.Concurrent;
using OpenInform.Core.Adoption;

namespace OpenInform.Server.Services;

/// <summary>
/// The adopt intent an admin sets per pending device: adopt_manual plus the
/// deadline of the 120 s ADOPTING window (docs/protocol/05-adoption.md).
/// In-memory for now, so intents do not survive a controller restart; a
/// device that informs after a restart simply returns to the pending/404
/// path until Adopt is clicked again.
/// </summary>
public sealed class AdoptionIntentStore
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _deadlines = new(StringComparer.Ordinal);

    /// <summary>Opens (or re-opens) the ADOPTING window for a device.</summary>
    public DateTimeOffset BeginAdopt(string mac, TimeSpan window)
    {
        var deadline = DateTimeOffset.UtcNow + window;
        _deadlines[mac] = deadline;
        return deadline;
    }

    public bool TryGetDeadline(string mac, out DateTimeOffset deadline)
        => _deadlines.TryGetValue(mac, out deadline);

    /// <summary>Drops the intent once adoption has completed.</summary>
    public void Clear(string mac) => _deadlines.TryRemove(mac, out _);
}
