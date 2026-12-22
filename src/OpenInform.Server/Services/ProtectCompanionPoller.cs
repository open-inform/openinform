using Microsoft.Extensions.Options;
using OpenInform.Unifi.Protect;

namespace OpenInform.Server.Services;

public sealed class ProtectCompanionPoller(
    IProtectInventorySource source,
    ProtectCompanionSnapshotStore store,
    IOptions<ProtectCompanionOptions> options,
    TimeProvider timeProvider,
    ILogger<ProtectCompanionPoller> logger) : BackgroundService
{
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (!options.Value.Enabled)
            return;

        var attemptedAtUtc = timeProvider.GetUtcNow();
        try
        {
            var snapshot = await source.ReadSnapshotAsync(ct);
            store.RecordSuccess(snapshot, attemptedAtUtc);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            store.RecordFailure(attemptedAtUtc);
            logger.LogWarning(ex, "Protect inventory refresh failed; the previous snapshot is stale");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            await RefreshAsync(stoppingToken);
            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(options.Value.PollIntervalSeconds),
                    timeProvider,
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
