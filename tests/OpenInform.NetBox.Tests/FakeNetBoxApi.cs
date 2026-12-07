using System.Text.Json.Nodes;

namespace OpenInform.NetBox.Tests;

/// <summary>
/// In-memory <see cref="INetBoxApi"/> implementing the small query dialect
/// the reconciler uses (slug=, name=, cf_openinform_id=, tag=, combined with '&').
/// </summary>
public sealed class FakeNetBoxApi : INetBoxApi
{
    public readonly Dictionary<string, List<JsonObject>> Collections = new(StringComparer.OrdinalIgnoreCase);
    private int _nextId = 1;

    public Task<List<JsonObject>> ListAsync(string collection, string query, CancellationToken ct)
    {
        var rows = Collections.GetValueOrDefault(collection) ?? [];
        foreach (var filter in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = filter.Split('=', 2);
            if (parts.Length != 2)
                continue;
            var (key, value) = (parts[0], Uri.UnescapeDataString(parts[1]));
            rows = key switch
            {
                "slug" => rows.Where(o => o["slug"]?.GetValue<string>() == value).ToList(),
                "name" => rows.Where(o => o["name"]?.GetValue<string>() == value).ToList(),
                "cf_openinform_id" => rows.Where(o =>
                    o["custom_fields"]?["openinform_id"]?.GetValue<string>() == value).ToList(),
                "tag" => rows.Where(o =>
                    o["tags"]?.AsArray().Any(t => true) == true).ToList(),
                _ => rows,
            };
        }

        return Task.FromResult(rows.Select(o => (JsonObject)o.DeepClone()).ToList());
    }

    public Task<JsonObject> CreateAsync(string collection, JsonObject payload, CancellationToken ct)
    {
        var row = (JsonObject)payload.DeepClone();
        row["id"] = _nextId++;
        if (!Collections.TryGetValue(collection, out var rows))
            Collections[collection] = rows = [];
        rows.Add(row);
        return Task.FromResult((JsonObject)row.DeepClone());
    }

    public Task PatchAsync(string collection, int id, JsonObject payload, CancellationToken ct)
    {
        var row = Collections[collection].Single(o => o["id"]!.GetValue<int>() == id);
        foreach (var (key, value) in payload)
            row[key] = value?.DeepClone();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string collection, int id, CancellationToken ct)
    {
        Collections[collection].RemoveAll(o => o["id"]!.GetValue<int>() == id);
        return Task.CompletedTask;
    }
}
