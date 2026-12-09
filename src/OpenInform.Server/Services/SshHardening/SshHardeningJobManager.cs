using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Services.SshHardening;

public sealed class SshHardeningJobManager(
    IServiceScopeFactory scopeFactory,
    ILogger<SshHardeningJobManager> logger) : ISshHardeningJobs, IHostedService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, RunningJob> _running = [];

    public async Task<SshHardeningJobView> StartAsync(
        string mac,
        int requestedByUserId,
        SshHardeningStartRequest request,
        CancellationToken cancellationToken = default)
    {
        SshHardeningExecutionRequest? execution = null;
        var handedOff = false;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            if (!await db.ControllerUsers.AnyAsync(u => u.Id == requestedByUserId && u.DisabledAt == null, cancellationToken))
            {
                throw new SshHardeningRequestException("The requesting controller user is not active.", 403);
            }

            var orchestrator = scope.ServiceProvider.GetRequiredService<SshHardeningOrchestrator>();
            var preparation = await orchestrator.ValidateStartAsync(mac, request, cancellationToken);
            execution = preparation.Execution;
            if (await db.SshHardeningJobs.AnyAsync(
                    j => j.DeviceId == preparation.Device.Id && SshHardeningStates.Active.Contains(j.State),
                    cancellationToken))
            {
                throw new SshHardeningRequestException("A hardening job is already active for this device.", 409);
            }

            var now = DateTime.UtcNow;
            var job = new SshHardeningJob
            {
                DeviceId = preparation.Device.Id,
                RequestedByUserId = requestedByUserId,
                State = SshHardeningStates.Queued,
                CurrentStep = SshHardeningSteps.ValidateRequest,
                RecoveryPublicKey = preparation.Execution!.RecoveryPublicKey,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.SshHardeningJobs.Add(job);
            await db.SaveChangesAsync(cancellationToken);

            var running = new RunningJob(new CancellationTokenSource());
            _running.Add(job.Id, running);
            running.Task = Task.Run(() => RunAsync(job.Id, execution!, running), CancellationToken.None);
            handedOff = true;
            return SshHardeningJobView.From(job, preparation.Device.MAC);
        }
        finally
        {
            if (!handedOff && execution is not null)
            {
                execution.Password = null;
            }

            request.Password = null;
            _gate.Release();
        }
    }

    public async Task<SshHardeningJobView> CancelAsync(
        string mac,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var device = await db.Devices.SingleOrDefaultAsync(d => d.MAC == mac, cancellationToken)
                ?? throw new SshHardeningRequestException("Device not found.", 404);
            var job = await db.SshHardeningJobs
                .Where(j => j.DeviceId == device.Id && SshHardeningStates.Active.Contains(j.State))
                .OrderByDescending(j => j.Id)
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new SshHardeningRequestException("No active hardening job exists for this device.", 409);
            if (_running.TryGetValue(job.Id, out var running))
            {
                job.State = SshHardeningStates.Canceling;
                job.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                await running.Cancellation.CancelAsync();
            }
            else
            {
                job.State = SshHardeningStates.Canceled;
                job.FailureReason = "Canceled before the job runner started; no device changes were attempted.";
                job.CompletedAt = DateTime.UtcNow;
                job.UpdatedAt = job.CompletedAt.Value;
                await db.SaveChangesAsync(cancellationToken);
            }

            return SshHardeningJobView.From(job, device.MAC);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        var interrupted = await db.SshHardeningJobs
            .Where(j => SshHardeningStates.Active.Contains(j.State))
            .ToListAsync(cancellationToken);
        foreach (var job in interrupted)
        {
            job.State = SshHardeningStates.Failed;
            job.FailureReason = "Controller restarted before completion; rollback could not resume. Verify access with the offline recovery key before retrying.";
            job.CompletedAt = DateTime.UtcNow;
            job.UpdatedAt = job.CompletedAt.Value;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        RunningJob[] jobs;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            jobs = _running.Values.ToArray();
            foreach (var job in jobs)
            {
                await job.Cancellation.CancelAsync();
            }
        }
        finally
        {
            _gate.Release();
        }

        await Task.WhenAll(jobs.Select(j => j.Task)).WaitAsync(cancellationToken);
    }

    private async Task RunAsync(int jobId, SshHardeningExecutionRequest request, RunningJob running)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var orchestrator = scope.ServiceProvider.GetRequiredService<SshHardeningOrchestrator>();
            await orchestrator.ExecuteAsync(jobId, request, running.Cancellation.Token);
        }
        catch (Exception exception)
        {
            logger.LogError(
                "SSH hardening job {JobId} stopped unexpectedly with {ExceptionType}",
                jobId,
                exception.GetType().Name);
            await MarkRunnerFailureAsync(jobId);
        }
        finally
        {
            request.Password = null;
            await _gate.WaitAsync();
            try
            {
                _running.Remove(jobId);
                running.Cancellation.Dispose();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private async Task MarkRunnerFailureAsync(int jobId)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var job = await db.SshHardeningJobs.SingleOrDefaultAsync(j => j.Id == jobId, CancellationToken.None);
            if (job is null || !SshHardeningStates.IsActive(job.State))
            {
                return;
            }

            job.State = SshHardeningStates.Failed;
            job.FailureReason = "The job runner stopped unexpectedly; verify device access and restrictions before retrying.";
            job.CompletedAt = DateTime.UtcNow;
            job.UpdatedAt = job.CompletedAt.Value;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Could not record the runner failure for SSH hardening job {JobId}: {ExceptionType}",
                jobId,
                exception.GetType().Name);
        }
    }

    private sealed class RunningJob(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public Task Task { get; set; } = Task.CompletedTask;
    }
}
