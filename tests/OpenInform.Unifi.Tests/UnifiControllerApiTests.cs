using System.Net;
using System.Text;

namespace OpenInform.Unifi.Tests;

/// <summary>
/// UnifiControllerApi against a stubbed HTTP transport: the login and the
/// devmgr "migrate" command shapes (proven live against 10.6.106), plus
/// the error paths.
/// </summary>
public class UnifiControllerApiTests
{
    private sealed record CapturedRequest(string Path, string Body);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new CapturedRequest(request.RequestUri!.PathAndQuery, body));
            return respond(request);
        }
    }

    private static HttpResponseMessage Ok() =>
        Ok("""{"meta":{"rc":"ok"},"data":[]}""");

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    [Fact]
    public async Task RepointDevice_LogsIn_ThenIssuesDevmgrMigrate()
    {
        var handler = new StubHandler(_ => Ok());
        var api = new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri("https://controller.test:8443") },
            "admin", "secret");

        await api.RepointDeviceAsync("default", "9c:05:d6:10:01:09", "http://198.51.100.47:8081/inform", CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/api/login", handler.Requests[0].Path);
        Assert.Contains("\"username\":\"admin\"", handler.Requests[0].Body);
        Assert.Contains("\"password\":\"secret\"", handler.Requests[0].Body);
        Assert.Equal("/api/s/default/cmd/devmgr", handler.Requests[1].Path);
        Assert.Contains("\"cmd\":\"migrate\"", handler.Requests[1].Body);
        Assert.Contains("\"mac\":\"9c:05:d6:10:01:09\"", handler.Requests[1].Body);
        Assert.Contains("\"inform_url\":\"http://198.51.100.47:8081/inform\"", handler.Requests[1].Body);
    }

    [Fact]
    public async Task CancelDeviceMigration_LogsIn_ThenIssuesDevmgrCancelMigrate()
    {
        var handler = new StubHandler(_ => Ok());
        var api = new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri("https://controller.test:8443") },
            "admin", "secret");

        await api.CancelDeviceMigrationAsync("default", "9c:05:d6:10:01:09", CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/api/s/default/cmd/devmgr", handler.Requests[1].Path);
        Assert.Contains("\"cmd\":\"cancel-migrate\"", handler.Requests[1].Body);
        Assert.Contains("\"mac\":\"9c:05:d6:10:01:09\"", handler.Requests[1].Body);
    }

    [Fact]
    public async Task RepointDevice_ApiError_Throws()
    {
        var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/cmd/devmgr")
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"meta":{"rc":"error","msg":"api.err.Invalid"}}""",
                        Encoding.UTF8, "application/json"),
                }
                : Ok());
        var api = new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri("https://controller.test:8443") },
            "admin", "secret");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            api.RepointDeviceAsync("default", "9c:05:d6:10:01:09", "http://198.51.100.47:8081/inform", CancellationToken.None));
    }

    [Fact]
    public async Task RepointDevice_WithoutCredentials_ThrowsBeforeAnyHttp()
    {
        var handler = new StubHandler(_ => Ok());
        var api = new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri("https://controller.test:8443") },
            null, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            api.RepointDeviceAsync("default", "9c:05:d6:10:01:09", "http://198.51.100.47:8081/inform", CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetDevice_ReadsFreshApiStatusWithoutDeviceKey()
    {
        var handler = new StubHandler(request =>
            request.Method == HttpMethod.Get
                ? Ok("""
                    {"meta":{"rc":"ok"},"data":[
                      {"mac":"aa:bb:cc:dd:ee:ff","name":"ap-1","model":"U7PRO",
                       "model_display":"U7 Pro","ip":"192.0.2.20","version":"8.0.0",
                       "adopted":true,"last_seen":1790000000,"state":5,
                       "inform_url":"http://192.0.2.10:8080/inform",
                       "migrate_inform_url":"http://198.51.100.47:8081/inform",
                       "inform_ip":"192.0.2.10","cfgversion":"abc123"}
                    ]}
                    """)
                : Ok());
        var api = new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri("https://controller.test:8443") },
            "admin", "secret");

        var device = await api.GetDeviceAsync(
            "default", "AA:BB:CC:DD:EE:FF", CancellationToken.None);

        Assert.NotNull(device);
        Assert.Equal("U7PRO", device.Model);
        Assert.True(device.Adopted);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1790000000).UtcDateTime, device.LastSeen);
        Assert.Equal("http://192.0.2.10:8080/inform", device.InformUrl);
        Assert.Equal(5, device.State);
        Assert.Equal("http://198.51.100.47:8081/inform", device.MigrateInformUrl);
        Assert.Null(device.AuthkeyHex);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/api/login", handler.Requests[0].Path);
        Assert.Equal("/api/s/default/stat/device", handler.Requests[1].Path);
    }

    [Fact]
    public async Task GetExpectedSystemCfg_ReadsOrderedDiagnosticLines()
    {
        var handler = new StubHandler(request =>
            request.Method == HttpMethod.Get
                ? Ok("""{"expected_system_cfg":["radio.1.phyname=wifi0","aaa.1.id=ssid","aaa.1.wpa.psk=secret"]}""")
                : Ok());
        var api = new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri("https://controller.test:8443") },
            "admin", "secret");

        var config = await api.GetExpectedSystemCfgAsync(
            "default", "24:5a:4c:10:00:40", CancellationToken.None);

        Assert.Equal("radio.1.phyname=wifi0\naaa.1.id=ssid\naaa.1.wpa.psk=secret\n", config);
        Assert.Equal("/diag/s/default/device/24:5a:4c:10:00:40", handler.Requests[1].Path);
    }

    [Fact]
    public async Task GetDevice_MissingDevice_ReturnsNull()
    {
        var handler = new StubHandler(_ => Ok());
        var api = new UnifiControllerApi(
            new HttpClient(handler) { BaseAddress = new Uri("https://controller.test:8443") },
            "admin", "secret");

        var device = await api.GetDeviceAsync(
            "default", "aa:bb:cc:dd:ee:ff", CancellationToken.None);

        Assert.Null(device);
    }
}
