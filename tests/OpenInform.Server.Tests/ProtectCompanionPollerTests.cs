using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenInform.Server.Services;
using OpenInform.Unifi.Protect;

namespace OpenInform.Server.Tests;

public class ProtectCompanionPollerTests
{
    private static readonly DateTimeOffset FirstAttempt = new(2026, 12, 20, 1, 2, 3, TimeSpan.Zero);
    private static readonly DateTimeOffset SecondAttempt = FirstAttempt.AddMinutes(1);

    private sealed class StubSource(Func<Task<ProtectInventorySnapshot>> read) : IProtectInventorySource
    {
        public int Calls { get; private set; }

        public Task<ProtectInventorySnapshot> ReadSnapshotAsync(CancellationToken ct = default)
        {
            Calls++;
            return read();
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ProtectCompanionOptions Options(bool enabled = true) => new()
    {
        Enabled = enabled,
        ConsoleBaseUrl = "https://protect-console.example.test/proxy/protect/integration",
        ApiKey = "test-only-protect-key",
    };

    private static ProtectInventorySnapshot Snapshot() => new(
        "https://protect-console.example.test/proxy/protect/integration",
        FirstAttempt,
        IsSimulated: false,
        Array.Empty<ProtectInventoryObject>(),
        "7.4.119");

    private static ProtectCompanionPoller Poller(
        StubSource source,
        ProtectCompanionSnapshotStore store,
        FixedTimeProvider timeProvider,
        bool enabled = true) => new(
            source,
            store,
            Microsoft.Extensions.Options.Options.Create(Options(enabled)),
            timeProvider,
            NullLogger<ProtectCompanionPoller>.Instance);

    [Fact]
    public async Task RefreshFailure_PreservesLastSuccessAndMarksItStale()
    {
        var fail = false;
        var source = new StubSource(() => fail
            ? Task.FromException<ProtectInventorySnapshot>(new HttpRequestException("test failure"))
            : Task.FromResult(Snapshot()));
        var store = new ProtectCompanionSnapshotStore();
        var timeProvider = new FixedTimeProvider(FirstAttempt);
        var poller = Poller(source, store, timeProvider);

        await poller.RefreshAsync();
        timeProvider.Now = SecondAttempt;
        fail = true;
        await poller.RefreshAsync();

        var state = store.Read();
        Assert.NotNull(state.Snapshot);
        Assert.Equal(FirstAttempt, state.LastSuccessUtc);
        Assert.Equal(SecondAttempt, state.LastAttemptUtc);
        Assert.NotNull(state.LastError);
        Assert.DoesNotContain("test failure", state.LastError);
        Assert.Equal(2, source.Calls);
    }

    [Fact]
    public async Task DisabledCompanion_DoesNotCallSource()
    {
        var source = new StubSource(() => Task.FromResult(Snapshot()));
        var store = new ProtectCompanionSnapshotStore();
        var poller = Poller(source, store, new FixedTimeProvider(FirstAttempt), enabled: false);

        await poller.RefreshAsync();

        Assert.Equal(0, source.Calls);
        Assert.Null(store.Read().Snapshot);
    }
}
