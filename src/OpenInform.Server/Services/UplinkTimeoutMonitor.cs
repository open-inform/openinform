namespace OpenInform.Server.Services;

public sealed class UplinkTimeoutMonitor(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<UplinkTimeoutMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<UplinkService>()
                    .MarkRollbackTimeoutsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to evaluate U5G rollback timeouts");
            }
            await Task.Delay(TimeSpan.FromSeconds(15), time, stoppingToken);
        }
    }
}
