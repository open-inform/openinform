using System.Net;
using System.Text;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace OpenInform.Server.Tests;

/// <summary>
/// POST /inform end to end against the real server pipeline
/// (docs/protocol/ chapters 03-05): unknown-device 404 + pending row, the
/// full Adopt flow, protocol-error statuses, and Snappy-compressed informs.
/// Distinct MACs per test: the class shares one factory and database.
/// </summary>
public class InformEndpointTests(OpenInformServerFactory factory) : IClassFixture<OpenInformServerFactory>
{
    private const string PendingMac = "245a4c1000b3";
    private const string AdoptMac = "245a4c1000a4";
    private const string GcmMac = "245a4c1000c5";

    private async Task<Device?> FindDeviceAsync(string mac)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
        return await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.MAC == mac);
    }

    [Fact]
    public async Task UnknownDevice_DefaultKeyInform_Returns404_AndCreatesPendingRow()
    {
        using var client = factory.CreateClient();
        var inform = InformFixtures.BuildInform(PendingMac, """{"cfgversion":"aaaaaaaaaaaaaaaa","model":"U7PG2"}""");

        var response = await client.PostAsync("/inform", InformFixtures.InformContent(inform));

        // Doc 05 step 1: default key while not adoptable -> INFORM_ERROR + HTTP 404,
        // but the pending record is kept for the admin UI.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var device = await FindDeviceAsync(PendingMac);
        Assert.NotNull(device);
        Assert.Equal(DeviceState.Pending, device.State);
        Assert.NotNull(device.LastInformAt);
        Assert.Contains("aaaaaaaaaaaaaaaa", device.LastInformJson);
        Assert.Null(device.AuthkeyHex);
    }

    [Fact]
    public async Task AdoptFlow_SetparamWithMgmtCfg_ThenNewKeyCompletesAdoption()
    {
        using var client = factory.CreateClient();
        const string json = """{"cfgversion":"bbbbbbbbbbbbbbbb","model":"U6-Lite"}""";

        // Step 1: factory-default inform before anyone clicked Adopt -> 404, pending row.
        var first = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(AdoptMac, json)));
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);

        // Step 2: admin clicks Adopt (accepts any MAC separator format).
        var adopt = await client.PostAsync("/api/devices/24:5a:4c:10:00:a4/adopt", content: null);
        Assert.Equal(HttpStatusCode.Accepted, adopt.StatusCode);

        // Step 3: next default-key inform gets setparam with mgmt_cfg carrying
        // the new per-device authkey and the configured URLs (doc 05 step 3-4).
        var second = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(AdoptMac, json)));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(InformFixtures.InformContentType, second.Content.Headers.ContentType?.MediaType);

        using var setparam = await InformFixtures.DecryptResponseAsync(second, InformCrypto.DefaultAuthKey);
        Assert.Equal("setparam", setparam.RootElement.GetProperty("_type").GetString());
        var mgmtCfg = InformFixtures.ParseMgmtCfg(setparam.RootElement.GetProperty("mgmt_cfg").GetString()!);
        Assert.True(mgmtCfg.ContainsKey("authkey"));
        Assert.Equal(OpenInformServerFactory.InformUrl, mgmtCfg["inform_url"]);
        Assert.Equal(OpenInformServerFactory.StunUrl, mgmtCfg["stun_url"]);
        Assert.True(mgmtCfg.ContainsKey("cfgversion"));

        var adopting = await FindDeviceAsync(AdoptMac);
        Assert.NotNull(adopting);
        Assert.Equal(DeviceState.Adopting, adopting.State);
        Assert.Equal(mgmtCfg["authkey"], adopting.AuthkeyHex);
        Assert.Equal(mgmtCfg["cfgversion"], adopting.CfgVersion);

        // Step 4: re-inform encrypted with the new authkey (doc 05 step 6) ->
        // adoption completes; routine inform answers noop.
        var third = await client.PostAsync("/inform",
            InformFixtures.InformContent(InformFixtures.BuildInform(AdoptMac,
                $$"""{"cfgversion":"{{mgmtCfg["cfgversion"]}}","model":"U6-Lite"}""", authKey: mgmtCfg["authkey"])));
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);

        using var noop = await InformFixtures.DecryptResponseAsync(third, mgmtCfg["authkey"]);
        Assert.Equal("noop", noop.RootElement.GetProperty("_type").GetString());
        Assert.Equal(10, noop.RootElement.GetProperty("interval").GetInt32());

        var adopted = await FindDeviceAsync(AdoptMac);
        Assert.NotNull(adopted);
        Assert.Equal(DeviceState.Adopted, adopted.State);
        Assert.NotNull(adopted.AdoptedAt);
    }

    [Fact]
    public async Task GcmInform_UnknownDevice_Returns404_AndCreatesPendingRow()
    {
        using var client = factory.CreateClient();
        var inform = InformFixtures.BuildInform(GcmMac, """{"cfgversion":"cccccccccccccccc"}""",
            flags: InformFlags.Encrypted | InformFlags.AesGcm);

        var response = await client.PostAsync("/inform", InformFixtures.InformContent(inform));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotNull(await FindDeviceAsync(GcmMac));
    }

    [Fact]
    public async Task GarbageBody_Returns400()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsync("/inform",
            InformFixtures.InformContent(Encoding.UTF8.GetBytes("this is not an inform message")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SnappyCompressedInform_CompletesAdoptionAndReturns200()
    {
        using var client = factory.CreateClient();
        const string mac = "245a4c1000d6";
        var snappy = new SnappyInformCompression();

        static InformEnvelope Envelope(string macHex, byte[] compressed, string authKey)
        {
            var iv = System.Security.Cryptography.RandomNumberGenerator.GetBytes(InformEnvelope.IvLength);
            return new InformEnvelope
            {
                HwAddr = Convert.FromHexString(macHex),
                Iv = iv,
                Flags = InformFlags.Encrypted | InformFlags.CompressedSnappy,
                Payload = InformCrypto.EncryptCbc(InformCrypto.ParseAuthKey(authKey), iv, compressed),
            };
        }

        var pending = await client.PostAsync("/inform", InformFixtures.InformContent(
            Envelope(mac, snappy.Compress(Encoding.UTF8.GetBytes("""{"cfgversion":"dddddddddddddddd"}""")), InformCrypto.DefaultAuthKey).Serialize()));
        Assert.Equal(HttpStatusCode.NotFound, pending.StatusCode);

        var adopt = await client.PostAsync("/api/devices/24:5a:4c:10:00:d6/adopt", content: null);
        Assert.Equal(HttpStatusCode.Accepted, adopt.StatusCode);

        var setparam = await client.PostAsync("/inform", InformFixtures.InformContent(
            Envelope(mac, snappy.Compress(Encoding.UTF8.GetBytes("""{"cfgversion":"dddddddddddddddd"}""")), InformCrypto.DefaultAuthKey).Serialize()));
        Assert.Equal(HttpStatusCode.OK, setparam.StatusCode);
        Assert.Equal(InformFlags.Encrypted, InformEnvelope.Parse(await setparam.Content.ReadAsByteArrayAsync()).Flags);
        using var setparamJson = await InformFixtures.DecryptResponseAsync(setparam, InformCrypto.DefaultAuthKey);
        var mgmtCfg = InformFixtures.ParseMgmtCfg(setparamJson.RootElement.GetProperty("mgmt_cfg").GetString()!);
        string newKey = mgmtCfg["authkey"];

        var adopted = await client.PostAsync("/inform", InformFixtures.InformContent(
            Envelope(mac, snappy.Compress(Encoding.UTF8.GetBytes($$"""{"cfgversion":"{{mgmtCfg["cfgversion"]}}"}""")), newKey).Serialize()));
        Assert.Equal(HttpStatusCode.OK, adopted.StatusCode);
        using var noop = await InformFixtures.DecryptResponseAsync(adopted, newKey);
        Assert.Equal("noop", noop.RootElement.GetProperty("_type").GetString());
        Assert.NotNull(await FindDeviceAsync(mac));
    }

    [Fact]
    public async Task SnappyCompressedInform_BadBlock_Returns400()
    {
        using var client = factory.CreateClient();
        var envelope = new InformEnvelope
        {
            HwAddr = Convert.FromHexString("245a4c1000d7"),
            Iv = System.Security.Cryptography.RandomNumberGenerator.GetBytes(InformEnvelope.IvLength),
            Flags = InformFlags.Encrypted | InformFlags.CompressedSnappy,
        };
        envelope.Payload = InformCrypto.EncryptCbc(
            InformCrypto.DefaultKeyBytes, envelope.Iv, [0xff, 0xff, 0xff, 0x0f, 0x00]);

        var response = await client.PostAsync("/inform", InformFixtures.InformContent(envelope.Serialize()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
