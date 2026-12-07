using System.Text.Json.Nodes;

namespace OpenInform.NetBox;

/// <summary>
/// Minimal async surface over the NetBox REST API (v4.7). Collections are
/// API paths without the /api/ prefix, e.g. "dcim/devices".
/// </summary>
public interface INetBoxApi
{
    /// <summary>All pages of a filtered list. <paramref name="query"/> is a
    /// query string without the leading '?', may be empty.</summary>
    Task<List<JsonObject>> ListAsync(string collection, string query, CancellationToken ct);

    /// <summary>First object matching the filter, or null.</summary>
    async Task<JsonObject?> FirstOrDefaultAsync(string collection, string query, CancellationToken ct)
        => (await ListAsync(collection, query, ct)).FirstOrDefault();

    Task<JsonObject> CreateAsync(string collection, JsonObject payload, CancellationToken ct);

    Task PatchAsync(string collection, int id, JsonObject payload, CancellationToken ct);

    Task DeleteAsync(string collection, int id, CancellationToken ct);
}
