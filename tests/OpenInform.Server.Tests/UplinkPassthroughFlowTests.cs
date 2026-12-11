using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OpenInform.Core.Inform;

namespace OpenInform.Server.Tests;

public class UplinkPassthroughFlowTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    private const string Mac = "245a4c200001";
    private const string MacColon = "24:5a:4c:20:00:01";

    [Fact]
    public async Task PrimaryInternet_LeaseDuringAck_Rollback_Converges()
    {
        using var client = factory.CreateClient();
        var (authKey, adoptionCfgVersion) = await AdoptAsync(client);
        using var adopted = await InformAsync(client, authKey, adoptionCfgVersion);
        Assert.Equal("noop", adopted.RootElement.GetProperty("_type").GetString());

        var configure = await client.PutAsJsonAsync($"/api/devices/{MacColon}/uplink", new
        {
            interfaceName = "eth9",
            apn = "fixture.apn",
            iccid = "00000000000000000000",
            authType = "PAP",
            pdpType = "IPv4v6",
            username = "fixture-user",
            password = "fixture-password",
            roaming = false,
            failoverTunnelAddress = "100.64.0.0",
            failoverTunnelNetmask = "255.255.255.254",
            recoveryInformUrl = OpenInformServerFactory.InformUrl,
        });
        Assert.Equal(HttpStatusCode.OK, configure.StatusCode);

        var primary = await client.PostAsJsonAsync($"/api/devices/{MacColon}/uplink/mode", new
        {
            mode = "primary_internet",
        });
        Assert.Equal(HttpStatusCode.Accepted, primary.StatusCode);

        using var primaryPush = await InformAsync(client, authKey, adoptionCfgVersion);
        Assert.Equal("setparam", primaryPush.RootElement.GetProperty("_type").GetString());
        var primaryCfgVersion = primaryPush.RootElement.GetProperty("cfgversion").GetString()!;
        var primaryCfg = primaryPush.RootElement.GetProperty("system_cfg").GetString()!;
        Assert.Contains("mbb.mode=primary_internet", primaryCfg);
        Assert.DoesNotContain("mbb.gre.tunnel.", primaryCfg);
        Assert.Equal(OpenInformServerFactory.InformUrl, InformUrl(primaryPush));

        using (var eventsClient = factory.CreateUnauthenticatedClient())
        using (var lease = await UplinkEventTestClient.PostAsync(eventsClient, LeaseJson(1), "flow-lease-1"))
            Assert.Equal(HttpStatusCode.OK, lease.StatusCode);

        using (var deferred = await GetUplinkAsync(client))
        {
            Assert.True(deferred.RootElement.GetProperty("provisionAckPending").GetBoolean());
            Assert.Equal("198.51.100.20", deferred.RootElement.GetProperty("lease").GetProperty("address").GetString());
            Assert.Equal(OpenInformServerFactory.InformUrl, deferred.RootElement.GetProperty("informUrl").GetString());
            Assert.Equal("http://198.51.100.20:8080/inform", deferred.RootElement.GetProperty("pendingInformUrl").GetString());
        }

        var blockedRollback = await client.PostAsync($"/api/devices/{MacColon}/uplink/rollback", null);
        Assert.Equal(HttpStatusCode.Conflict, blockedRollback.StatusCode);

        using var late = await InformAsync(client, authKey, adoptionCfgVersion);
        Assert.Equal("noop", late.RootElement.GetProperty("_type").GetString());

        using var endpointPush = await InformAsync(client, authKey, primaryCfgVersion);
        Assert.Equal("setparam", endpointPush.RootElement.GetProperty("_type").GetString());
        Assert.Equal("http://198.51.100.20:8080/inform", InformUrl(endpointPush));
        Assert.Contains("mbb.mode=primary_internet", endpointPush.RootElement.GetProperty("system_cfg").GetString());
        var endpointCfgVersion = endpointPush.RootElement.GetProperty("cfgversion").GetString()!;
        Assert.NotEqual(primaryCfgVersion, endpointCfgVersion);

        using (var acknowledged = await GetUplinkAsync(client))
        {
            Assert.Equal("primary_internet", acknowledged.RootElement.GetProperty("acknowledgedMode").GetString());
            Assert.Equal("http://198.51.100.20:8080/inform", acknowledged.RootElement.GetProperty("informUrl").GetString());
            Assert.Equal(JsonValueKind.Null, acknowledged.RootElement.GetProperty("pendingInformUrl").ValueKind);
        }

        using var endpointAck = await InformAsync(client, authKey, endpointCfgVersion);
        Assert.Equal("noop", endpointAck.RootElement.GetProperty("_type").GetString());

        var rollback = await client.PostAsync($"/api/devices/{MacColon}/uplink/rollback", null);
        Assert.Equal(HttpStatusCode.Accepted, rollback.StatusCode);

        using var failoverPush = await InformAsync(client, authKey, endpointCfgVersion);
        Assert.Equal("setparam", failoverPush.RootElement.GetProperty("_type").GetString());
        var failoverCfg = failoverPush.RootElement.GetProperty("system_cfg").GetString()!;
        Assert.Contains("mbb.mode=failover", failoverCfg);
        Assert.Contains("mbb.gre.tunnel.ip=100.64.0.0", failoverCfg);
        Assert.Contains("mbb.gre.tunnel.netmask=255.255.255.254", failoverCfg);
        Assert.Equal(OpenInformServerFactory.InformUrl, InformUrl(failoverPush));
        var failoverCfgVersion = failoverPush.RootElement.GetProperty("cfgversion").GetString()!;

        using var failoverAck = await InformAsync(client, authKey, failoverCfgVersion);
        Assert.Equal("noop", failoverAck.RootElement.GetProperty("_type").GetString());
        using var final = await GetUplinkAsync(client);
        Assert.Equal("failover", final.RootElement.GetProperty("acknowledgedMode").GetString());
        Assert.Equal(OpenInformServerFactory.InformUrl, final.RootElement.GetProperty("informUrl").GetString());
    }

    private static string LeaseJson(int generation) =>
        $$"""{"interface":"eth9","address":"198.51.100.20","prefix_length":24,"gateway":"198.51.100.1","event":"acquired","generation":{{generation}}}""";

    private static string InformUrl(JsonDocument push) =>
        InformFixtures.ParseMgmtCfg(push.RootElement.GetProperty("mgmt_cfg").GetString()!)["inform_url"];

    private async Task<JsonDocument> GetUplinkAsync(HttpClient client)
    {
        var response = await client.GetAsync($"/api/devices/{MacColon}/uplink");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }

    private static async Task<(string AuthKey, string CfgVersion)> AdoptAsync(HttpClient client)
    {
        const string inform = """{"cfgversion":"1111111111111111","model":"U5GMAXO","model_display":"U5G-Max-Outdoor","version":"8.0.4.19980"}""";
        var first = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(Mac, inform)));
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);

        var adopt = await client.PostAsync($"/api/devices/{MacColon}/adopt", null);
        Assert.Equal(HttpStatusCode.Accepted, adopt.StatusCode);

        var second = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(Mac, inform)));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var setparam = await InformFixtures.DecryptResponseAsync(second, InformCrypto.DefaultAuthKey);
        var mgmt = InformFixtures.ParseMgmtCfg(setparam.RootElement.GetProperty("mgmt_cfg").GetString()!);
        return (mgmt["authkey"], mgmt["cfgversion"]);
    }

    private static async Task<JsonDocument> InformAsync(HttpClient client, string authKey, string cfgVersion)
    {
        var json = $$"""{"cfgversion":"{{cfgVersion}}","model":"U5GMAXO","model_display":"U5G-Max-Outdoor","version":"8.0.4.19980"}""";
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(Mac, json, authKey: authKey)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await InformFixtures.DecryptResponseAsync(response, authKey);
    }
}
