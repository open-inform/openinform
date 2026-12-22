namespace OpenInform.Unifi.Protect;

public sealed class ProtectCompanionOptions
{
    public const string SectionName = "ProtectCompanion";
    public const string IntegrationPath = "/proxy/protect/integration";

    public bool Enabled { get; set; }

    public string ConsoleBaseUrl { get; set; } = "";

    public string ApiKey { get; set; } = "";

    public string PinnedCertificateSha256 { get; set; } = "";

    public string ExpectedProtectVersion { get; set; } = ProtectIntegrationInventorySource.SupportedApplicationVersion;

    public int PollIntervalSeconds { get; set; } = 60;

    public int RequestTimeoutSeconds { get; set; } = 15;

    public Uri CreateConsoleBaseUri()
    {
        if (!Uri.TryCreate(ConsoleBaseUrl, UriKind.Absolute, out var uri) || !IsValidConsoleUri(uri))
            throw new InvalidOperationException("The Protect integration base URL is invalid.");
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (PollIntervalSeconds is < 15 or > 3600)
            errors.Add("PollIntervalSeconds must be between 15 and 3600.");

        if (RequestTimeoutSeconds is < 1 or > 300)
            errors.Add("RequestTimeoutSeconds must be between 1 and 300.");

        if (!string.IsNullOrWhiteSpace(ConsoleBaseUrl) &&
            (!Uri.TryCreate(ConsoleBaseUrl, UriKind.Absolute, out var uri) || !IsValidConsoleUri(uri)))
        {
            errors.Add(
                "ConsoleBaseUrl must be an absolute HTTPS URL with path /proxy/protect/integration, " +
                "without credentials, query, or fragment.");
        }

        if (Enabled && string.IsNullOrWhiteSpace(ConsoleBaseUrl))
            errors.Add("ConsoleBaseUrl is required when the Protect companion is enabled.");

        if (Enabled && string.IsNullOrWhiteSpace(ApiKey))
            errors.Add("ApiKey is required when the Protect companion is enabled.");

        if (ApiKey.Any(char.IsControl))
            errors.Add("ApiKey must not contain control characters.");

        if (!string.IsNullOrWhiteSpace(PinnedCertificateSha256) &&
            !ProtectCertificatePinning.TryNormalize(PinnedCertificateSha256, out _))
        {
            errors.Add(ProtectCertificatePinning.InvalidPinMessage);
        }

        if (ExpectedProtectVersion != ProtectIntegrationInventorySource.SupportedApplicationVersion)
        {
            errors.Add(
                $"ExpectedProtectVersion must be {ProtectIntegrationInventorySource.SupportedApplicationVersion} " +
                "for this adapter.");
        }

        return errors;
    }

    private static bool IsValidConsoleUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) &&
        string.IsNullOrEmpty(uri.Fragment) &&
        uri.AbsolutePath.TrimEnd('/') == IntegrationPath;
}
