using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace OpenInform.NetBox;

/// <summary>HttpClient-backed <see cref="INetBoxApi"/>.</summary>
public sealed class NetBoxClient : INetBoxApi
{
    private readonly HttpClient _http;

    public NetBoxClient(HttpClient http)
    {
        _http = http;
    }

    public static NetBoxClient Create(NetBoxOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.BaseUrl))
            throw new InvalidOperationException("NetBox:BaseUrl is required when NetBox:Enabled is true.");
        if (string.IsNullOrWhiteSpace(options.Token))
            throw new InvalidOperationException("NetBox:Token is required when NetBox:Enabled is true.");

        var handler = new HttpClientHandler();
        if (options.TlsSkipVerify)
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;

        var http = new HttpClient(handler)
        {
            BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/api/"),
            Timeout = TimeSpan.FromSeconds(30),
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", options.Token);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return new NetBoxClient(http);
    }

    public async Task<List<JsonObject>> ListAsync(string collection, string query, CancellationToken ct)
    {
        var results = new List<JsonObject>();
        var url = $"{collection}/?limit=1000" + (query.Length > 0 ? "&" + query : "");
        while (url is not null)
        {
            var page = await SendAsync<JsonObject>(HttpMethod.Get, url, null, ct);
            foreach (var item in page["results"]!.AsArray())
                results.Add(item!.AsObject());
            url = page["next"]?.GetValue<string>();
            // NetBox returns absolute URLs for paging; strip back to relative.
            if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var abs))
                url = abs.PathAndQuery.TrimStart('/').Replace("api/", "");
        }

        return results;
    }

    public async Task<JsonObject> CreateAsync(string collection, JsonObject payload, CancellationToken ct)
        => await SendAsync<JsonObject>(HttpMethod.Post, $"{collection}/", payload, ct);

    public async Task PatchAsync(string collection, int id, JsonObject payload, CancellationToken ct)
        => await SendAsync<JsonObject>(HttpMethod.Patch, $"{collection}/{id}/", payload, ct);

    public async Task DeleteAsync(string collection, int id, CancellationToken ct)
        => await SendAsync<object>(HttpMethod.Delete, $"{collection}/{id}/", null, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, JsonObject? payload, CancellationToken ct)
        where T : class
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload);

        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new NetBoxApiException(
                $"NetBox {method} {url} failed: {(int)response.StatusCode} {body[..Math.Min(body.Length, 500)]}");
        }

        if (typeof(T) == typeof(object))
            return (T)(object)new object();
        return (await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct))!;
    }
}

public sealed class NetBoxApiException : Exception
{
    public NetBoxApiException(string message) : base(message) { }
}
