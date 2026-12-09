using Microsoft.EntityFrameworkCore;
using OpenInform.Data;

namespace OpenInform.Server.Services.SshHardening;

public sealed record SshProvisioningPolicyDecision(bool PreserveHardenedSsh, string? Reason);

public interface ISshProvisioningPolicy
{
    Task<SshProvisioningPolicyDecision> EvaluateAsync(int deviceId, CancellationToken cancellationToken = default);
}

/// <summary>Tells provision generation when legacy SSH password settings must be omitted.</summary>
public sealed class SshProvisioningPolicy(OpenInformDbContext db) : ISshProvisioningPolicy
{
    public async Task<SshProvisioningPolicyDecision> EvaluateAsync(
        int deviceId,
        CancellationToken cancellationToken = default)
    {
        var jobs = await db.SshHardeningJobs.AsNoTracking()
            .Where(j => j.DeviceId == deviceId)
            .Select(j => new { j.State, j.CurrentStep })
            .ToListAsync(cancellationToken);
        var preserve = jobs.Any(j =>
            j.State == SshHardeningStates.Succeeded ||
            SshHardeningStates.IsActive(j.State) ||
            SshHardeningSteps.ReachedFirewallRestriction(j.CurrentStep));
        return preserve
            ? new SshProvisioningPolicyDecision(true, "An SSH hardening job is active, completed, or reached a restricted state.")
            : new SshProvisioningPolicyDecision(false, null);
    }
}
