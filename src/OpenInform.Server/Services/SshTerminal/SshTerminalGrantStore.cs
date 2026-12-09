using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace OpenInform.Server.Services.SshTerminal;

public sealed record SshTerminalGrant(
    int UserId,
    string Username,
    int DeviceId,
    string DeviceMAC,
    string DeviceIdentity,
    string Reason,
    DateTimeOffset ExpiresAt);

public sealed record SshTerminalTicket(string Token, DateTimeOffset ExpiresAt);

public sealed class SshTerminalGrantStore(IOptions<SshTerminalOptions> options, TimeProvider time)
{
    private readonly Dictionary<string, SshTerminalGrant> _grants = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public SshTerminalTicket CreateTicket(int userId, string username, Data.Entities.Device device, string reason)
    {
        var ticketBytes = RandomNumberGenerator.GetBytes(32);
        var ticket = Convert.ToBase64String(ticketBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var grant = new SshTerminalGrant(
            userId, username, device.Id, device.MAC,
            device.Name ?? device.ModelDisplay ?? device.Model ?? device.MAC,
            reason, time.GetUtcNow().Add(options.Value.GrantLifetime));
        lock (_sync)
        {
            PruneExpired();
            _grants.Add(Hash(ticket), grant);
        }
        return new(ticket, grant.ExpiresAt);
    }

    public bool TryConsume(string? ticket, int userId, out SshTerminalGrant? grant)
    {
        grant = null;
        if (string.IsNullOrWhiteSpace(ticket) || ticket.Length != 43)
            return false;
        lock (_sync)
        {
            PruneExpired();
            var hash = Hash(ticket);
            if (!_grants.Remove(hash, out var found) || found.UserId != userId)
                return false;
            grant = found;
            return true;
        }
    }

    private void PruneExpired()
    {
        var now = time.GetUtcNow();
        foreach (var pair in _grants.Where(pair => pair.Value.ExpiresAt <= now).ToArray())
            _grants.Remove(pair.Key);
    }

    private static string Hash(string ticket) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(ticket)));
}
