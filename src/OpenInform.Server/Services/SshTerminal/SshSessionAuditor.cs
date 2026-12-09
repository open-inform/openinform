using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Services.SshTerminal;

public interface ISshSessionAuditor
{
    Task<long> StartAsync(SshTerminalGrant grant, string sourceAddress, string hostKeyFingerprint, CancellationToken cancellationToken);
    Task CompleteAsync(long id, string outcome, CancellationToken cancellationToken = default);
}

public sealed class SshSessionAuditor(OpenInformDbContext db) : ISshSessionAuditor
{
    public async Task<long> StartAsync(
        SshTerminalGrant grant,
        string sourceAddress,
        string hostKeyFingerprint,
        CancellationToken cancellationToken)
    {
        var audit = new SshSessionAudit
        {
            UserId = grant.UserId,
            Username = grant.Username[..Math.Min(grant.Username.Length, 64)],
            DeviceId = grant.DeviceId,
            DeviceIdentity = grant.DeviceIdentity[..Math.Min(grant.DeviceIdentity.Length, 128)],
            DeviceMAC = grant.DeviceMAC,
            StartedAt = DateTime.UtcNow,
            Outcome = "active",
            SourceAddress = sourceAddress[..Math.Min(sourceAddress.Length, 45)],
            HostKeySha256Fingerprint = hostKeyFingerprint,
            Reason = grant.Reason,
        };
        db.SshSessionAudits.Add(audit);
        await db.SaveChangesAsync(cancellationToken);
        return audit.Id;
    }

    public async Task CompleteAsync(long id, string outcome, CancellationToken cancellationToken = default)
    {
        var audit = await db.SshSessionAudits.FindAsync([id], cancellationToken);
        if (audit is null)
            return;
        audit.EndedAt = DateTime.UtcNow;
        audit.Outcome = outcome[..Math.Min(outcome.Length, 32)];
        audit.FailureReason = outcome is "closed" or "cancelled" ? null : outcome;
        await db.SaveChangesAsync(cancellationToken);
    }
}
