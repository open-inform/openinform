using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services.SshHardening;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Tests;

public sealed class SshHardeningJobManagerTests
{
    [Fact]
    public async Task Start_RejectsAnActiveDeviceJobAndDiscardsRequestPassword()
    {
        using var fixture = new SshHardeningTestFixture();
        await using var provider = CreateProvider(fixture);
        var manager = provider.GetRequiredService<SshHardeningJobManager>();
        var request = fixture.NewStartRequest();

        var exception = await Assert.ThrowsAsync<SshHardeningRequestException>(() =>
            manager.StartAsync(fixture.Device.MAC, fixture.User.Id, request, CancellationToken.None));

        Assert.Equal(409, exception.StatusCode);
        Assert.Null(request.Password);
        Assert.Equal(0, fixture.Connections.ConnectCount);
        Assert.Empty(fixture.Bootstrap.Commands);
    }

    [Fact]
    public async Task CancelBeforeRunnerStarts_MarksCanceledWithoutTouchingDevice()
    {
        using var fixture = new SshHardeningTestFixture();
        await using var provider = CreateProvider(fixture);
        var manager = provider.GetRequiredService<SshHardeningJobManager>();

        var result = await manager.CancelAsync(fixture.Device.MAC, CancellationToken.None);

        Assert.Equal(SshHardeningStates.Canceled, result.State);
        Assert.Contains("no device changes", result.FailureReason);
        Assert.NotNull(result.CompletedAt);
        Assert.Equal(0, fixture.Connections.ConnectCount);
        Assert.Empty(fixture.Bootstrap.Commands);
    }

    [Fact]
    public async Task HostedStartup_MarksInterruptedJobsFailedWithoutClaimingRollback()
    {
        using var fixture = new SshHardeningTestFixture();
        await using var provider = CreateProvider(fixture);
        var manager = provider.GetRequiredService<SshHardeningJobManager>();

        await manager.StartAsync(CancellationToken.None);
        await fixture.Db.Entry(fixture.Job).ReloadAsync();

        Assert.Equal(SshHardeningStates.Failed, fixture.Job.State);
        Assert.Contains("rollback could not resume", fixture.Job.FailureReason);
        Assert.NotNull(fixture.Job.CompletedAt);
        Assert.Equal(0, fixture.Connections.ConnectCount);
        Assert.Empty(fixture.Bootstrap.Commands);
    }

    [Fact]
    public async Task BackgroundJob_CompletesAndClearsBothPasswordReferences()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Db.SshHardeningJobs.Remove(fixture.Job);
        await fixture.Db.SaveChangesAsync();
        await using var provider = CreateProvider(fixture);
        var manager = provider.GetRequiredService<SshHardeningJobManager>();
        var request = fixture.NewStartRequest();

        var queued = await manager.StartAsync(fixture.Device.MAC, fixture.User.Id, request, CancellationToken.None);
        var completed = await WaitForTerminalStateAsync(provider, queued.Id);

        Assert.Null(request.Password);
        Assert.Equal(SshHardeningStates.Succeeded, completed.State);
        Assert.Equal(7, fixture.Connections.ConnectCount);
        await manager.StopAsync(CancellationToken.None);
    }

    private static ServiceProvider CreateProvider(SshHardeningTestFixture fixture)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSshHardening();
        services.AddSingleton<IDeviceSshConnections>(fixture.Connections);
        services.AddSingleton<ISshBootstrapClient>(fixture.Bootstrap);
        services.AddSingleton<ISshHardeningProfileResolver>(fixture.Resolver);
        services.AddDbContext<OpenInformSqliteDbContext>(options => options.UseSqlite(fixture.Connection));
        services.AddScoped<OpenInformDbContext>(sp => sp.GetRequiredService<OpenInformSqliteDbContext>());
        return services.BuildServiceProvider();
    }

    private static async Task<SshHardeningJob> WaitForTerminalStateAsync(ServiceProvider provider, int jobId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var job = await db.SshHardeningJobs.AsNoTracking()
                .SingleAsync(j => j.Id == jobId, timeout.Token);
            if (!SshHardeningStates.IsActive(job.State))
            {
                return job;
            }

            await Task.Delay(20, timeout.Token);
        }
    }
}
