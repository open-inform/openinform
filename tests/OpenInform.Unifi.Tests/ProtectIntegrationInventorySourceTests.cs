using System.Net;
using System.Text;
using OpenInform.Unifi.Protect;

namespace OpenInform.Unifi.Tests;

public class ProtectIntegrationInventorySourceTests
{
    private const string TestKey = "test-only-protect-key";
    private static readonly DateTimeOffset ObservedAt = new(2026, 12, 20, 1, 2, 3, TimeSpan.Zero);

    private sealed record CapturedRequest(HttpMethod Method, string Path, string? ApiKey, bool HasBody);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            request.Headers.TryGetValues("X-API-Key", out var values);
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri!.AbsolutePath,
                values?.SingleOrDefault(),
                request.Content is not null));
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ObservedAt;
    }

    private static ProtectCompanionOptions Options() => new()
    {
        Enabled = true,
        ConsoleBaseUrl = "https://protect-console.example.test/proxy/protect/integration",
        ApiKey = TestKey,
    };

    private static ProtectIntegrationInventorySource Source(StubHandler handler) => new(
        new HttpClient(handler),
        Options(),
        new FixedTimeProvider());

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Response(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath switch
        {
            "/proxy/protect/integration/v1/meta/info" => Json(
                """{"applicationVersion":"7.4.119"}"""),
            "/proxy/protect/integration/v1/bridges" => Json(
                """[{"id":"bridge-example-001","modelKey":"USL-Gateway","state":"CONNECTED","type":"USL-Gateway","name":"Example gateway"}]"""),
            "/proxy/protect/integration/v1/sensors" => Json(
                """[{"id":"sensor-example-001","modelKey":"USL-Sensor","state":"CONNECTED","name":"Example sensor"}]"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };

    [Fact]
    public async Task DocumentedGetContract_MapsSyntheticInventoryWithoutWrites()
    {
        var handler = new StubHandler(Response);

        var snapshot = await Source(handler).ReadSnapshotAsync();

        Assert.False(snapshot.IsSimulated);
        Assert.Equal("7.4.119", snapshot.ApplicationVersion);
        Assert.Equal(ObservedAt, snapshot.ObservedAtUtc);
        Assert.Equal(2, snapshot.Objects.Count);
        Assert.Contains(snapshot.Objects, item =>
            item.Kind == ProtectInventoryObjectKind.Gateway &&
            item.ExternalId == "bridge-example-001" &&
            item.Model == "USL-Gateway" &&
            item.Status == "CONNECTED" &&
            item.FirmwareVersion is null);
        Assert.Contains(snapshot.Objects, item =>
            item.Kind == ProtectInventoryObjectKind.Sensor &&
            item.ExternalId == "sensor-example-001");
        Assert.Equal(
            new[]
            {
                "/proxy/protect/integration/v1/meta/info",
                "/proxy/protect/integration/v1/bridges",
                "/proxy/protect/integration/v1/sensors",
            },
            handler.Requests.Select(request => request.Path));
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(TestKey, request.ApiKey);
            Assert.False(request.HasBody);
        });
    }

    [Fact]
    public async Task UnexpectedProtectVersion_StopsBeforeInventoryRequests()
    {
        var handler = new StubHandler(_ => Json("""{"applicationVersion":"7.4.120"}"""));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Source(handler).ReadSnapshotAsync());

        Assert.Contains("7.4.120", exception.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task HttpFailure_DoesNotIncludeCredentialOrResponseBody()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("private response must not escape"),
        });

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Source(handler).ReadSnapshotAsync());

        Assert.DoesNotContain(TestKey, exception.Message);
        Assert.DoesNotContain("private response", exception.Message);
    }

    [Fact]
    public async Task MissingObjectIdentity_FailsClosed()
    {
        var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/bridges")
                ? Json("""[{"modelKey":"USL-Gateway"}]""")
                : Response(request));

        await Assert.ThrowsAsync<InvalidDataException>(() => Source(handler).ReadSnapshotAsync());

        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task DisabledCompanion_CannotMakeRequests()
    {
        var handler = new StubHandler(Response);
        var options = Options();
        options.Enabled = false;
        var source = new ProtectIntegrationInventorySource(new HttpClient(handler), options);

        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadSnapshotAsync());

        Assert.Empty(handler.Requests);
    }
}
