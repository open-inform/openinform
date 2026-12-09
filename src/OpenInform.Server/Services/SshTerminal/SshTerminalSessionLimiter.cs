using Microsoft.Extensions.Options;

namespace OpenInform.Server.Services.SshTerminal;

public sealed class SshTerminalSessionLimiter(IOptions<SshTerminalOptions> options)
{
    private readonly Dictionary<(int UserId, int DeviceId), int> _sessions = new();
    private readonly object _sync = new();
    private int _total;

    public IDisposable? TryAcquire(int userId, int deviceId)
    {
        lock (_sync)
        {
            var key = (userId, deviceId);
            _sessions.TryGetValue(key, out var pairCount);
            if (_total >= options.Value.MaximumSessions || pairCount >= options.Value.MaximumSessionsPerUserAndDevice)
                return null;
            _sessions[key] = pairCount + 1;
            _total++;
            return new Lease(this, key);
        }
    }

    private void Release((int UserId, int DeviceId) key)
    {
        lock (_sync)
        {
            if (!_sessions.TryGetValue(key, out var count))
                return;
            if (count == 1)
                _sessions.Remove(key);
            else
                _sessions[key] = count - 1;
            _total--;
        }
    }

    private sealed class Lease(SshTerminalSessionLimiter owner, (int UserId, int DeviceId) key) : IDisposable
    {
        private SshTerminalSessionLimiter? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(key);
    }
}
