namespace OpenInform.Server.Configuration;

/// <summary>Authentication settings for the administrative API and GUI.</summary>
public sealed class AdminOptions
{
    public const string SectionName = "Admin";

    /// <summary>Bearer token required by every /api endpoint.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Explicit opt-in for plain-HTTP test deployments; production stays Secure-only.</summary>
    public bool AllowInsecureCookies { get; set; }
}
