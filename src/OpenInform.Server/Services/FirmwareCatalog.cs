using System.Text.Json;
using Microsoft.Extensions.Options;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

/// <summary>One importable firmware image: a version of a platform family (rawModel).</summary>
public sealed record FirmwareImage(
    string RawModel,
    string Version,
    string FileName,
    string? Sha256,
    string? Md5,
    string? Notes);

/// <summary>
/// The operator-managed firmware catalog at &lt;Root&gt;/firmware-catalog.json
/// (docs/firmware-upgrades.md, "Firmware store"). Keyed by rawModel (the
/// platform family, e.g. USWED36) because that is what the download URL is
/// filed under; each platform lists the device models that take its images,
/// since devices never report their rawModel in informs.
/// </summary>
public sealed class FirmwareCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly FirmwareOptions _options;
    private readonly ILogger<FirmwareCatalog> _logger;

    public FirmwareCatalog(IOptions<FirmwareOptions> options, ILogger<FirmwareCatalog> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public string CatalogPath => Path.Combine(_options.Root, "firmware-catalog.json");

    /// <summary>
    /// Resolves the image to offer a device: <paramref name="version"/> when
    /// given, otherwise the highest catalog version for the device's
    /// platform. Returns null when the device model is not in the catalog or
    /// the image file is missing from the store.
    /// </summary>
    public FirmwareImage? Resolve(string? modelDisplay, string? model, string? version)
    {
        var catalog = Load();
        var platform = catalog?.Platforms.FirstOrDefault(p =>
            (modelDisplay is not null && p.Models.Contains(modelDisplay, StringComparer.OrdinalIgnoreCase))
            || (model is not null && p.Models.Contains(model, StringComparer.OrdinalIgnoreCase)));
        if (platform is null)
            return null;

        var image = version is not null
            ? platform.Versions.FirstOrDefault(v => v.Version == version)
            : platform.Versions.OrderByDescending(v => v.Version, FirmwareVersionComparer.Instance).FirstOrDefault();
        if (image is null)
            return null;

        var path = ImagePath(image with { RawModel = platform.RawModel });
        if (!File.Exists(path))
        {
            _logger.LogWarning("Firmware image missing from store: {Path}", path);
            return null;
        }

        return image with { RawModel = platform.RawModel };
    }

    /// <summary>The on-disk path of an image: &lt;Root&gt;/&lt;rawModel&gt;/&lt;version&gt;/&lt;file&gt;.</summary>
    public string ImagePath(FirmwareImage image)
    {
        return Path.Combine(_options.Root, image.RawModel, image.Version, image.FileName);
    }

    /// <summary>
    /// Looks up an image by its URL triple, for the download endpoint.
    /// Only images present in the catalog are served.
    /// </summary>
    public FirmwareImage? Find(string rawModel, string version, string fileName)
    {
        var catalog = Load();
        return catalog?.Platforms
            .Where(p => p.RawModel == rawModel)
            .SelectMany(p => p.Versions.Select(v => v with { RawModel = p.RawModel }))
            .FirstOrDefault(i => i.Version == version && i.FileName == fileName);
    }

    /// <summary>
    /// The whole catalog for the admin API: every platform and version, with
    /// whether the image file is actually present in the store.
    /// </summary>
    public IReadOnlyList<object> List()
    {
        var catalog = Load();
        if (catalog is null)
            return [];

        return catalog.Platforms.Select(p => (object)new
        {
            p.RawModel,
            p.Models,
            Versions = p.Versions.Select(v => new
            {
                v.Version,
                v.FileName,
                v.Sha256,
                v.Md5,
                v.Notes,
                FilePresent = File.Exists(ImagePath(v with { RawModel = p.RawModel })),
            }),
        }).ToList();
    }

    private CatalogFile? Load()
    {
        if (!File.Exists(CatalogPath))
        {
            _logger.LogWarning("Firmware catalog not found at {Path}", CatalogPath);
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CatalogFile>(File.ReadAllText(CatalogPath), JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Firmware catalog at {Path} is not valid JSON", CatalogPath);
            return null;
        }
    }

    // Firmware versions are dotted numerics of varying depth (2.1.8.971,
    // 6.5.59); System.Version parses both and orders them correctly.
    private sealed class FirmwareVersionComparer : IComparer<string>
    {
        public static readonly FirmwareVersionComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            var px = Version.TryParse(x, out var vx);
            var py = Version.TryParse(y, out var vy);
            return (px, py) switch
            {
                (true, true) => vx!.CompareTo(vy!),
                (true, false) => 1,
                (false, true) => -1,
                _ => string.CompareOrdinal(x, y),
            };
        }
    }

    private sealed record CatalogFile(List<PlatformEntry> Platforms);

    private sealed record PlatformEntry(string RawModel, List<string> Models, List<FirmwareImage> Versions);
}
