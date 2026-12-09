using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using OpenInform.Server.Services;

namespace OpenInform.Server.Tests;

public sealed class SecurityHeadersMiddlewareTests
{
    private static Task<IHost> CreateHost()
    {
        return new HostBuilder()
            .ConfigureWebHost(webHost => webHost.UseTestServer().Configure(app =>
                app.UseSecurityHeaders().Run(context => context.Response.WriteAsync("ok"))))
            .StartAsync();
    }

    [Fact]
    public async Task HttpsApiResponseHasRestrictiveSecurityHeaders()
    {
        using var host = await CreateHost();
        using var client = host.GetTestClient();

        using var response = await client.GetAsync("https://localhost/api/auth/me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("script-src 'self';", policy);
        Assert.Contains("style-src-elem 'self'", policy);
        Assert.Contains("connect-src 'self' https: wss:", policy);
        Assert.Contains("object-src 'none'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", policy);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("same-origin", response.Headers.GetValues("Cross-Origin-Opener-Policy").Single());
        Assert.Equal("max-age=31536000", response.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task HttpResponseOmitsHstsAndDoesNotDisableStaticCaching()
    {
        using var host = await CreateHost();
        using var client = host.GetTestClient();

        using var response = await client.GetAsync("http://localhost/vendor/xterm.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        Assert.False(response.Headers.Contains("Cache-Control"));
        Assert.True(response.Headers.Contains("Content-Security-Policy"));
    }
}
