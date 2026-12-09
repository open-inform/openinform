using System.Collections.Concurrent;

namespace OpenInform.Server.Services.Identity;

public sealed class ControllerLoginThrottle(TimeProvider time)
{
    private const int MaximumFailures = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, FailureWindow> _failures = new();

    public TimeSpan? RetryAfter(string key)
    {
        if (!_failures.TryGetValue(key, out var failure))
            return null;
        var retryAfter = failure.LockedUntil - time.GetUtcNow();
        if (retryAfter > TimeSpan.Zero)
            return retryAfter;
        if (time.GetUtcNow() - failure.FirstFailure > Window)
            _failures.TryRemove(key, out _);
        return null;
    }

    public TimeSpan? RecordFailure(string key)
    {
        var now = time.GetUtcNow();
        var failure = _failures.AddOrUpdate(key,
            _ => new FailureWindow(now, 1, DateTimeOffset.MinValue),
            (_, current) => now - current.FirstFailure > Window
                ? new FailureWindow(now, 1, DateTimeOffset.MinValue)
                : current with
                {
                    Count = current.Count + 1,
                    LockedUntil = current.Count + 1 >= MaximumFailures
                        ? now + Window
                        : current.LockedUntil,
                });
        var retryAfter = failure.LockedUntil - now;
        return retryAfter > TimeSpan.Zero ? retryAfter : null;
    }

    public void Reset(string key) => _failures.TryRemove(key, out _);

    private sealed record FailureWindow(DateTimeOffset FirstFailure, int Count, DateTimeOffset LockedUntil);
}
