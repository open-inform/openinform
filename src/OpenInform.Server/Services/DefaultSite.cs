using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Services;

/// <summary>The single fallback site devices land in before any site configuration exists.</summary>
public static class DefaultSite
{
    public static async Task<Site> GetOrCreateAsync(OpenInformDbContext db, CancellationToken ct)
    {
        var site = await db.Sites.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
        if (site is null)
        {
            site = new Site { Name = "Default", Description = "Devices discovered by inform before any site is configured" };
            db.Sites.Add(site);
        }
        return site;
    }
}
