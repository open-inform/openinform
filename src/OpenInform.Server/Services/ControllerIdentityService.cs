using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Core.Inform;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

/// <summary>
/// The stable controller identity values pushed in the system_cfg unifi.*
/// header (docs/protocol/11-system-cfg.md): a per-controller identity
/// key (unifi.key / switch.wevent.key, 32 hex chars in the captures) and the
/// per-site anonymous_site_id (uuid) and siteid (24 hex chars, Mongo
/// ObjectId shape on the real controller). Values are minted on first use
/// and persisted in the Settings table so they survive restarts; the
/// identity key is a secret and must never be logged.
/// </summary>
public sealed class ControllerIdentityService(OpenInformDbContext db, IOptions<OpenInformOptions> options)
{
    private const string IdentityKeySetting = "controller.identity_key";

    /// <summary>
    /// The identity key pushed as unifi.key / switch.wevent.key to devices
    /// without a per-device authkey. Configured via OpenInform:IdentityKey or
    /// minted once and persisted.
    /// </summary>
    public Task<string> GetIdentityKeyAsync(CancellationToken ct = default) =>
        !string.IsNullOrWhiteSpace(options.Value.IdentityKey)
            ? Task.FromResult(options.Value.IdentityKey)
            : GetOrCreateAsync(IdentityKeySetting, InformCrypto.GenerateAuthKey, ct);

    /// <summary>anonymous_site_id: a stable uuid per site.</summary>
    public Task<string> GetSiteAnonymousIdAsync(int siteId, CancellationToken ct = default) =>
        GetOrCreateAsync($"site.{siteId}.anonymous_id", () => Guid.NewGuid().ToString(), ct);

    /// <summary>unifi.siteid: 24 hex chars per site, Mongo ObjectId shape.</summary>
    public Task<string> GetSiteObjectIdAsync(int siteId, CancellationToken ct = default) =>
        GetOrCreateAsync($"site.{siteId}.object_id",
            () => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant(), ct);

    private async Task<string> GetOrCreateAsync(string key, Func<string> mint, CancellationToken ct)
    {
        var setting = await db.Settings.FindAsync([key], ct);
        if (setting is not null)
            return setting.Value;

        var value = mint();
        var entry = db.Settings.Add(new Setting { Key = key, Value = value });
        try
        {
            await db.SaveChangesAsync(ct);
            return value;
        }
        catch (DbUpdateException)
        {
            // A concurrent request minted the same key first; use the winner.
            entry.State = EntityState.Detached;
            return (await db.Settings.AsNoTracking().SingleAsync(s => s.Key == key, ct)).Value;
        }
    }
}
