using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenInform.Unifi.Protect;

/// <summary>
/// Reads only OpenInform's explicitly simulated fixture schema. This is not a
/// UniFi Protect API schema and must not be used as evidence of compatibility.
/// </summary>
public sealed class SimulatedProtectInventorySource(Func<Stream> openFixture) : IProtectInventorySource
{
    public const string FixtureSchema = "openinform.simulated-protect-inventory.v1";
    public const string RequiredAssumption =
        "SIMULATED ONLY - not a UniFi Protect API schema or compatibility claim.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
    };

    public async Task<ProtectInventorySnapshot> ReadSnapshotAsync(CancellationToken ct = default)
    {
        using var stream = openFixture();
        SimulatedDocument? document;
        try
        {
            document = await JsonSerializer.DeserializeAsync<SimulatedDocument>(stream, JsonOptions, ct);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The simulated Protect fixture is not valid JSON.", ex);
        }

        if (document?.Schema != FixtureSchema || document.Assumption != RequiredAssumption)
            throw new InvalidDataException("The fixture must declare the simulated schema and assumption verbatim.");

        var snapshot = document.Snapshot ??
            throw new InvalidDataException("The simulated fixture has no snapshot.");

        if (string.IsNullOrWhiteSpace(snapshot.Source) || snapshot.ObservedAtUtc == default)
            throw new InvalidDataException("The simulated snapshot requires a source and observation time.");

        var objects = snapshot.Objects ??
            throw new InvalidDataException("The simulated snapshot has no object list.");
        var identities = new HashSet<(string, ProtectInventoryObjectKind)>();

        foreach (var item in objects)
        {
            if (string.IsNullOrWhiteSpace(item.ExternalId))
                throw new InvalidDataException("Every simulated object requires an external ID.");
            if (!identities.Add((item.ExternalId, item.Kind)))
                throw new InvalidDataException("Simulated object identities must be unique within each kind.");
        }

        return new ProtectInventorySnapshot(
            snapshot.Source,
            snapshot.ObservedAtUtc,
            IsSimulated: true,
            objects.Select(item => new ProtectInventoryObject(
                item.ExternalId!,
                item.Kind,
                item.DisplayName,
                item.Model,
                item.FirmwareVersion,
                item.Status)).ToArray());
    }

    private sealed record SimulatedDocument
    {
        public string? Schema { get; init; }
        public string? Assumption { get; init; }
        public SimulatedSnapshot? Snapshot { get; init; }
    }

    private sealed record SimulatedSnapshot
    {
        public string? Source { get; init; }
        public DateTimeOffset ObservedAtUtc { get; init; }
        public List<SimulatedObject>? Objects { get; init; }
    }

    private sealed record SimulatedObject
    {
        public string? ExternalId { get; init; }

        [JsonConverter(typeof(JsonStringEnumConverter<ProtectInventoryObjectKind>))]
        public ProtectInventoryObjectKind Kind { get; init; }

        public string? DisplayName { get; init; }
        public string? Model { get; init; }
        public string? FirmwareVersion { get; init; }
        public string? Status { get; init; }
    }
}
