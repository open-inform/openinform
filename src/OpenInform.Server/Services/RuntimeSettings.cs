using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Services;

/// <summary>
/// Operator-flipped runtime switches persisted in the Settings KV table, so
/// they survive restarts (unlike the in-memory AdoptionIntentStore).
/// </summary>
public sealed class RuntimeSettings(OpenInformDbContext db)
{
    /// <summary>When "1", a factory-key inform from a pending device opens the ADOPTING window without an Adopt click.</summary>
    public const string AutoadoptKey = "autoadopt";

    public async Task<bool> GetBoolAsync(string key, CancellationToken ct = default)
        => (await db.Settings.FindAsync([key], ct))?.Value == "1";

    public async Task SetBoolAsync(string key, bool value, CancellationToken ct = default)
    {
        var setting = await db.Settings.FindAsync([key], ct);
        if (setting is null)
            db.Settings.Add(new Setting { Key = key, Value = value ? "1" : "0" });
        else
            setting.Value = value ? "1" : "0";
        await db.SaveChangesAsync(ct);
    }
}
