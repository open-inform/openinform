using System.Reflection;
using System.Text;
using OpenInform.Unifi.Protect;

namespace OpenInform.Unifi.Tests;

public class ProtectCompanionTests
{
    private static string FixturePath => Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "simulated-protect-inventory.json");

    private static SimulatedProtectInventorySource FixtureSource() =>
        new(() => File.OpenRead(FixturePath));

    private static SimulatedProtectInventorySource JsonSource(string json) =>
        new(() => new MemoryStream(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public async Task SimulatedFixture_ReadsGatewayAndSensor_WithoutClaimingLiveCompatibility()
    {
        var snapshot = await FixtureSource().ReadSnapshotAsync();

        Assert.True(snapshot.IsSimulated);
        Assert.Equal("https://protect-console.example.test", snapshot.Source);
        Assert.Equal(2, snapshot.Objects.Count);
        Assert.Contains(snapshot.Objects, item =>
            item.Kind == ProtectInventoryObjectKind.Gateway && item.ExternalId == "gateway-sim-001");
        Assert.Contains(snapshot.Objects, item =>
            item.Kind == ProtectInventoryObjectKind.Sensor && item.ExternalId == "sensor-sim-001");
        Assert.All(snapshot.Objects, item => Assert.Equal("0.0.0-simulated", item.FirmwareVersion));
    }

    [Theory]
    [InlineData("""{"schema":"other"}""")]
    [InlineData("""{"schema":"openinform.simulated-protect-inventory.v1"}""")]
    [InlineData("""{"schema":"openinform.simulated-protect-inventory.v1","assumption":"SIMULATED ONLY - not a UniFi Protect API schema or compatibility claim.","snapshot":{"source":"simulated","observedAtUtc":"2026-01-02T03:04:05Z"}}""")]
    public async Task SimulatedFixture_RejectsMissingSimulationMarkersOrObjects(string json)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => JsonSource(json).ReadSnapshotAsync());
    }

    [Fact]
    public async Task SimulatedFixture_RejectsDuplicateIdentityWithinKind()
    {
        var json = (await File.ReadAllTextAsync(FixturePath))
            .Replace("sensor-sim-001", "gateway-sim-001")
            .Replace("\"kind\": \"Sensor\"", "\"kind\": \"Gateway\"");

        await Assert.ThrowsAsync<InvalidDataException>(() => JsonSource(json).ReadSnapshotAsync());
    }

    [Fact]
    public void InventoryBoundary_HasOnlyTheReadSnapshotOperation()
    {
        var methods = typeof(IProtectInventorySource).GetMethods(BindingFlags.Public | BindingFlags.Instance);

        Assert.Single(methods);
        Assert.Equal("ReadSnapshotAsync", methods[0].Name);
    }

    [Fact]
    public void Options_Defaults_AreDisabledAndValid()
    {
        var options = new ProtectCompanionOptions();

        Assert.False(options.Enabled);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Options_Enabled_RequiresApiKeyAndDocumentedIntegrationUrl()
    {
        var options = new ProtectCompanionOptions
        {
            Enabled = true,
            ConsoleBaseUrl = "https://protect-console.example.test/proxy/protect/integration",
        };

        Assert.Contains(options.Validate(), error => error.Contains("ApiKey is required"));

        options.ApiKey = "test-only-protect-key";
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Options_RejectsUnexpectedProtectVersion()
    {
        var options = new ProtectCompanionOptions { ExpectedProtectVersion = "7.4.120" };

        Assert.Contains(options.Validate(), error => error.Contains("ExpectedProtectVersion"));
    }

    [Theory]
    [InlineData("http://protect-console.example.test/proxy/protect/integration")]
    [InlineData("https://user:password@protect-console.example.test/proxy/protect/integration")]
    [InlineData("https://protect-console.example.test/proxy/protect/integration/?key=value")]
    [InlineData("https://protect-console.example.test")]
    public void Options_RejectsUnsafeConsoleUrls(string url)
    {
        var options = new ProtectCompanionOptions { ConsoleBaseUrl = url };

        Assert.Contains(options.Validate(), error => error.Contains("absolute HTTPS URL"));
    }

    [Theory]
    [InlineData(14, 15)]
    [InlineData(3601, 15)]
    [InlineData(60, 0)]
    [InlineData(60, 301)]
    public void Options_RejectsInvalidTiming(int pollSeconds, int timeoutSeconds)
    {
        var options = new ProtectCompanionOptions
        {
            PollIntervalSeconds = pollSeconds,
            RequestTimeoutSeconds = timeoutSeconds,
        };

        Assert.NotEmpty(options.Validate());
    }
}
