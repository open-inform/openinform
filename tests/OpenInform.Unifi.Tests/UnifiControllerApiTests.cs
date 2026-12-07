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
        new(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"meta":{"rc":"ok"},"data":[]}""", Encoding.UTF8, "application/json"),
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
}
