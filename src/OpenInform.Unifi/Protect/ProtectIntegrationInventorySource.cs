using System.Text.Json;

namespace OpenInform.Unifi.Protect;

/// <summary>Read-only client for the documented Protect 7.4.119 integration API.</summary>
public sealed class ProtectIntegrationInventorySource : IProtectInventorySource
{
    public const string SupportedApplicationVersion = "7.4.119";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
    };

    private readonly HttpClient _http;
    private readonly ProtectCompanionOptions _options;
    private readonly TimeProvider _timeProvider;

    public ProtectIntegrationInventorySource(
        HttpClient http,
        ProtectCompanionOptions options,
        TimeProvider? timeProvider = null)
    {
        _http = http;
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (!string.IsNullOrWhiteSpace(options.ConsoleBaseUrl))
            ConfigureBaseAddress();
    }

    public async Task<ProtectInventorySnapshot> ReadSnapshotAsync(CancellationToken ct = default)
    {
        if (!_options.Enabled)
            throw new InvalidOperationException("The Protect companion is disabled.");
        if (_options.Validate().Count != 0)
            throw new InvalidOperationException("The Protect companion configuration is invalid.");

        ConfigureBaseAddress();
        var metadata = await GetAsync<ProtectMetadata>("v1/meta/info", ct);
        if (metadata.ApplicationVersion != SupportedApplicationVersion)
        {
            throw new InvalidDataException(
                $"Protect application version {metadata.ApplicationVersion ?? "<missing>"} is not supported; " +
                $"expected {SupportedApplicationVersion}.");
        }

        var bridges = await GetAsync<List<ProtectBridge>>("v1/bridges", ct);
        var sensors = await GetAsync<List<ProtectSensor>>("v1/sensors", ct);
        var objects = new List<ProtectInventoryObject>(bridges.Count + sensors.Count);
        var identities = new HashSet<(string, ProtectInventoryObjectKind)>();

        foreach (var bridge in bridges)
        {
            var id = RequireId(bridge.Id, "bridge");
            AddIdentity(identities, id, ProtectInventoryObjectKind.Gateway);
            objects.Add(new ProtectInventoryObject(
                id,
                ProtectInventoryObjectKind.Gateway,
                bridge.Name,
                bridge.ModelKey ?? bridge.Type,
                FirmwareVersion: null,
                bridge.State));
        }

        foreach (var sensor in sensors)
        {
            var id = RequireId(sensor.Id, "sensor");
            AddIdentity(identities, id, ProtectInventoryObjectKind.Sensor);
            objects.Add(new ProtectInventoryObject(
                id,
                ProtectInventoryObjectKind.Sensor,
                sensor.Name,
                sensor.ModelKey,
                FirmwareVersion: null,
                sensor.State));
        }

        return new ProtectInventorySnapshot(
            _http.BaseAddress!.AbsoluteUri.TrimEnd('/'),
            _timeProvider.GetUtcNow(),
            IsSimulated: false,
            objects,
            metadata.ApplicationVersion);
    }

    private void ConfigureBaseAddress()
    {
        var baseUri = _options.CreateConsoleBaseUri();
        if (_http.BaseAddress is null)
            _http.BaseAddress = baseUri;
        else if (_http.BaseAddress != baseUri)
            throw new InvalidOperationException("The HTTP client base address does not match the Protect configuration.");
    }

    private async Task<T> GetAsync<T>(string relativePath, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, relativePath);
        request.Headers.Add("X-API-Key", _options.ApiKey);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Protect API GET {relativePath} returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct)
                ?? throw new InvalidDataException($"Protect API GET {relativePath} returned an empty JSON value.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Protect API GET {relativePath} returned invalid JSON.", ex);
        }
    }

    private static string RequireId(string? id, string kind) =>
        !string.IsNullOrWhiteSpace(id)
            ? id
            : throw new InvalidDataException($"A Protect {kind} response is missing its id.");

    private static void AddIdentity(
        HashSet<(string, ProtectInventoryObjectKind)> identities,
        string id,
        ProtectInventoryObjectKind kind)
    {
        if (!identities.Add((id, kind)))
            throw new InvalidDataException($"Protect returned duplicate {kind} identity {id}.");
    }

    private sealed record ProtectMetadata
    {
        public string? ApplicationVersion { get; init; }
    }

    private sealed record ProtectBridge
    {
        public string? Id { get; init; }
        public string? ModelKey { get; init; }
        public string? State { get; init; }
        public string? Type { get; init; }
        public string? Name { get; init; }
    }

    private sealed record ProtectSensor
    {
        public string? Id { get; init; }
        public string? ModelKey { get; init; }
        public string? State { get; init; }
        public string? Name { get; init; }
    }
}
