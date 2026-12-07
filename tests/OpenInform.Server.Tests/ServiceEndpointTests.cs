using System.Net;
using System.Text.Json;

namespace OpenInform.Server.Tests;

/// <summary>GET /status and GET /ident per docs/protocol/08-http-api.md.</summary>
public class ServiceEndpointTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Fact]
    public async Task GetStatus_ReturnsHealthShape()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.True(root.GetProperty("server_running").GetBoolean());
        Assert.True(root.GetProperty("up").GetBoolean());
        Assert.True(root.GetProperty("db_connected").GetBoolean());
        Assert.Equal(OpenInformServerFactory.ControllerUuid, root.GetProperty("uuid").GetString());
        Assert.True(root.TryGetProperty("server_version", out _));
    }

    [Fact]
    public async Task GetIdent_ReturnsControllerUuidAsJsonp()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/ident");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/javascript", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal($"callback({{\"controller_uuid\":\"{OpenInformServerFactory.ControllerUuid}\"}});", body);
    }

    [Fact]
    public async Task GetIdent_CallbackQueryParamOverridesFunctionName()
    {
        using var client = factory.CreateClient();

        var body = await client.GetStringAsync("/ident?callback=myApp.render");

        Assert.StartsWith("myApp.render(", body);
    }

    [Fact]
    public async Task GetIdent_InvalidCallbackFallsBackToDefault()
    {
        using var client = factory.CreateClient();

        var body = await client.GetStringAsync("/ident?callback=alert(1)");

        Assert.StartsWith("callback(", body);
    }
}
