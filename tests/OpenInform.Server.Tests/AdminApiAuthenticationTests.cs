using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace OpenInform.Server.Tests;

public class AdminApiAuthenticationTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    [Theory]
    [InlineData("/api/devices")]
    [InlineData("/api/settings/autoadopt")]
    [InlineData("/api/supported-models")]
    [InlineData("/api/firmware/images")]
    [InlineData("/api/unifi-neighbor/status")]
    [InlineData("/api/future-admin-endpoint")]
    public async Task AdminApi_WithoutKey_Returns401(string path)
    {
        using var client = factory.CreateUnauthenticatedClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public async Task AdminApi_WithWrongKey_Returns401WithoutEchoingCredentials()
    {
        using var client = factory.CreateUnauthenticatedClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-key");

        var response = await client.GetAsync("/api/devices");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("wrong-key", body);
        Assert.DoesNotContain(OpenInformServerFactory.AdminApiKey, body);
    }

    [Fact]
    public async Task AdminApi_WithConfiguredKey_Returns200()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/devices");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/status")]
    [InlineData("/ident")]
    [InlineData("/healthz/db")]
    [InlineData("/dl/firmware-cached/model/version/file.bin")]
    public async Task DeviceAndHealthEndpoints_DoNotRequireAdminKey(string path)
    {
        using var client = factory.CreateUnauthenticatedClient();

        var response = await client.GetAsync(path);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}

public class UnconfiguredAdminApiTests : IClassFixture<UnconfiguredAdminServerFactory>
{
    private readonly UnconfiguredAdminServerFactory _factory;

    public UnconfiguredAdminApiTests(UnconfiguredAdminServerFactory factory) => _factory = factory;

    [Fact]
    public async Task MissingServerKey_FailsClosedWithoutStoppingDeviceEndpoints()
    {
        using var client = _factory.CreateClient();

        var admin = await client.GetAsync("/api/devices");
        var status = await client.GetAsync("/status");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, admin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }
}

public sealed class UnconfiguredAdminServerFactory : OpenInformServerFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Admin:ApiKey"] = null });
        });
    }
}
