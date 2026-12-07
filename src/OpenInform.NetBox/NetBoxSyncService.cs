using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenInform.Data;

namespace OpenInform.NetBox;

/// <summary>
/// Background reconcile loop: full mirror on start and every interval,
/// woken early by <see cref="SyncTrigger"/>. NetBox outages only cost a
/// log line; the controller's own work is never blocked by them.
/// </summary>
public sealed class NetBoxSyncService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly INetBoxApi _api;
    private readonly SyncTrigger _trigger;
    private readonly NetBoxOptions _options;
    private readonly ILogger<NetBoxSyncService> _logger;

    public NetBoxSyncService(
        IServiceScopeFactory scopeFactory,
        INetBoxApi api,
        SyncTrigger trigger,
        IOptions<NetBoxOptions> options,
        ILogger<NetBoxSyncService> logger)
    {
        _scopeFactory = scopeFactory;
        _api = api;
        _trigger = trigger;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.ReconcileIntervalMinutes));
        if (!_options.Enabled)
        {
            _logger.LogInformation("NetBox sync disabled (NetBox:Enabled=false)");
            while (!stoppingToken.IsCancellationRequested)
                await _trigger.WaitAsync(interval, stoppingToken);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
                var snapshot = await NetBoxSnapshotLoader.LoadAsync(db, stoppingToken);
                var stats = await new NetBoxReconciler(_api).ReconcileAsync(snapshot, stoppingToken);
                _logger.LogInformation(
                    "NetBox reconcile: {Created} created, {Updated} updated, {Deleted} deleted, {Unchanged} unchanged",
                    stats.Created, stats.Updated, stats.Deleted, stats.Unchanged);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "NetBox reconcile failed; retrying at next interval");
            }

            await _trigger.WaitAsync(interval, stoppingToken);
        }
    }
}
