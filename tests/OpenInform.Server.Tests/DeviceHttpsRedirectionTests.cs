using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace OpenInform.Server.Tests;

public sealed class DeviceHttpsRedirectionTests
{
    private static HttpClient CreateHttpClientWithHttpsConfigured(OpenInformServerFactory factory) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["HTTPS_PORT"] = "8444",
                    ["Kestrel:Endpoints:Https:Url"] = "https://0.0.0.0:8444",
                });
            });
        }).CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://localhost:8081"),
            AllowAutoRedirect = false,
        });

    [Fact]
    public async Task DeviceInform_OverHttp_IsNotRedirectedWhenHttpsListenerConfigured()
    {
        using var factory = new OpenInformServerFactory();
        using var client = CreateHttpClientWithHttpsConfigured(factory);

        using var response = await client.PostAsync("/inform", new ByteArrayContent("invalid"u8.ToArray()));

        Assert.NotEqual(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/status")]
    [InlineData("/ident")]
    public async Task DeviceDiscoveryEndpoints_OverHttp_AreNotRedirectedWhenHttpsListenerConfigured(string path)
    {
        using var factory = new OpenInformServerFactory();
        using var client = CreateHttpClientWithHttpsConfigured(factory);

        using var response = await client.GetAsync(path);

        Assert.True(response.IsSuccessStatusCode, $"{path} returned {(int)response.StatusCode}");
    }

    [Fact]
    public async Task DeviceFirmwareDownload_OverHttp_IsNotRedirectedWhenHttpsListenerConfigured()
    {
        using var factory = new OpenInformServerFactory();
        using var client = CreateHttpClientWithHttpsConfigured(factory);

        using var response = await client.GetAsync("/dl/firmware-cached/U5GMAXO/8.0.4.19980/test.bin");

        Assert.NotEqual(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Found, response.StatusCode);
    }

    [Fact]
    public async Task AdminPage_OverHttp_IsStillRedirectedWhenHttpsListenerConfigured()
    {
        using var factory = new OpenInformServerFactory();
        using var client = CreateHttpClientWithHttpsConfigured(factory);

        using var response = await client.GetAsync("/api/devices");

        Assert.True(
            response.StatusCode == HttpStatusCode.TemporaryRedirect || response.StatusCode == HttpStatusCode.Found,
            $"Expected redirect for /api/devices, got {(int)response.StatusCode}");
    }
}
