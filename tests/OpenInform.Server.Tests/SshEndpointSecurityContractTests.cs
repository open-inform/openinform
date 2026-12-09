using System.Net;
using System.Net.Http.Json;

namespace OpenInform.Server.Tests;

public class SshEndpointSecurityContractTests
{
    [Fact]
    public async Task LegacyAdminKey_CannotSatisfyStepUp()
    {
        using var factory = new OpenInformServerFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/auth/step-up", new { code = "123456" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task LegacyAdminKey_CannotCreateTerminalGrant()
    {
        using var factory = new OpenInformServerFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/devices/001122334455/ssh/grants",
            new { reason = "authorization contract test" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AnonymousRequest_CannotCreateTerminalGrant()
    {
        using var factory = new OpenInformServerFactory();
        using var client = factory.CreateUnauthenticatedClient();

        using var response = await client.PostAsJsonAsync(
            "/api/devices/001122334455/ssh/grants",
            new { reason = "authorization contract test" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AnonymousRequest_CannotOpenTerminal()
    {
        using var factory = new OpenInformServerFactory();
        using var client = factory.CreateUnauthenticatedClient();

        using var response = await client.GetAsync(
            "/api/ssh/terminal?ticket=anonymous-contract-test-ticket");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
