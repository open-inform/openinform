using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Data;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

/// <summary>
/// ControllerIdentityService.GetOrCreateAsync races when several informs
/// arrive concurrently on a fresh database (observed live 2026-09-24: two
/// switches migrating in the same second, UNIQUE constraint failed:
/// Settings.Key, one inform 500'd). The loser must reuse the winner's
/// value, not crash.
/// </summary>
public class ControllerIdentityTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Fact]
    public async Task ConcurrentMint_SingleWinner_NoException()
    {
        const int siteId = 999;
        using var start = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            start.Wait();
            using var scope = factory.Services.CreateScope();
            var identity = scope.ServiceProvider.GetRequiredService<ControllerIdentityService>();
            return await identity.GetSiteAnonymousIdAsync(siteId);
        })).ToArray();

        start.Set();
        var values = await Task.WhenAll(tasks);

        Assert.Single(values.Distinct());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        Assert.Equal(1, await db.Settings.CountAsync(s => s.Key == $"site.{siteId}.anonymous_id"));
    }
}
