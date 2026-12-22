using System.Text;

namespace OpenInform.Core.Config;

/// <summary>A validated setting from a captured per-device AP configuration.</summary>
public sealed record ApConfigSetting(string Key, string Value);

/// <summary>
/// Per-device AP intent captured during migration. Controller-owned identity and
/// checksum fields are excluded; endpoint values are replaced when rendered.
/// </summary>
public sealed record ApMigrationProfile(
    int SchemaVersion,
    string Model,
    IReadOnlyList<ApConfigSetting> Settings)
{
    public const int CurrentSchemaVersion = 1;

    private static readonly HashSet<string> ExcludedKeys = new(StringComparer.Ordinal)
    {
        "system.anonymousid",
        "system.device_id",
        "system.cfgversion",
        "system.crc32",
    };

    public static ApMigrationProfile FromCapturedSystemCfg(string model, string systemCfg)
    {
        if (!IsU7Pro(model))
            throw new ArgumentException("Only U7PRO AP migration profiles are supported.", nameof(model));
        ArgumentNullException.ThrowIfNull(systemCfg);

        var settings = new List<ApConfigSetting>();
        foreach (var rawLine in systemCfg.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var separator = line.IndexOf('=');
            if (separator <= 0)
                throw new FormatException($"Invalid AP configuration line: {line}");
            var key = line[..separator];
            if (!IsValidKey(key))
                throw new FormatException($"Invalid AP configuration key: {key}");
            if (ExcludedKeys.Contains(key))
                continue;
            var value = line[(separator + 1)..];
            if (value.Contains('\0') || value.Length > 4096)
                throw new FormatException($"Invalid AP configuration value for {key}");
            settings.Add(new ApConfigSetting(key, value));
        }

        var profile = new ApMigrationProfile(CurrentSchemaVersion, "U7PRO", settings);
        profile.Validate();
        return profile;
    }

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
            throw new ArgumentException("Unsupported AP migration profile schema version.");
        if (!IsU7Pro(Model))
            throw new ArgumentException("Only U7PRO AP migration profiles are supported.");
        if (Settings.Count == 0 || Settings.Count > 4096)
            throw new ArgumentException("AP migration profile settings are empty or too large.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var setting in Settings)
        {
            if (!IsValidKey(setting.Key) || ExcludedKeys.Contains(setting.Key))
                throw new ArgumentException($"Invalid AP configuration key: {setting.Key}");
            if (setting.Value is null || setting.Value.Contains('\0') || setting.Value.Length > 4096)
                throw new ArgumentException($"Invalid AP configuration value for {setting.Key}");
            keys.Add(setting.Key);
        }
        if (!keys.Contains("aaa.1.id") || !keys.Contains("radio.1.phyname"))
            throw new ArgumentException("AP migration profile must contain radio and SSID intent.");
    }

    internal string Render(ProvisionContext context)
    {
        Validate();
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["unifi.version"] = context.ControllerVersion,
            ["unifi.anonymous_controller_id"] = context.AnonymousControllerId,
            ["unifi.anonymous_site_id"] = context.AnonymousSiteId,
            ["unifi.reporterid"] = context.ReporterId,
            ["unifi.siteid"] = context.SiteIdHex,
            ["unifi.mcip"] = context.MulticastIp,
            ["unifi.key"] = context.DeviceAuthKey,
        };
        var output = new StringBuilder(Settings.Count * 32);
        foreach (var setting in Settings)
        {
            var value = replacements.GetValueOrDefault(setting.Key, setting.Value);
            output.Append(setting.Key).Append('=').Append(value).Append('\n');
        }
        return output.ToString();
    }

    private static bool IsU7Pro(string? model) =>
        string.Equals(model, "U7PRO", StringComparison.OrdinalIgnoreCase)
        || string.Equals(model, "U7-Pro", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidKey(string? key) =>
        !string.IsNullOrEmpty(key)
        && key.Length <= 256
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
}
