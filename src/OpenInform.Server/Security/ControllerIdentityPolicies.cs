namespace OpenInform.Server.Security;

public static class ControllerIdentityPolicies
{
    public const string Viewer = "Viewer";
    public const string Operator = "Operator";
    public const string SecurityAdmin = "SecurityAdmin";
    public const string SecurityAdminStepUp = "SecurityAdminStepUp";
}

public static class ControllerIdentityDefaults
{
    public const string AuthenticationScheme = "OpenInform.Controller";
    public const string CookieName = "OpenInform.Controller";
    public const string LegacyApiKeyAuthentication = "OpenInform.LegacyApiKey";
    public static readonly TimeSpan StepUpLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
}

public static class ControllerIdentityClaimTypes
{
    public const string SecurityStamp = "openinform:security-stamp";
    public const string TotpEnabled = "openinform:totp-enabled";
    public const string SteppedUpAt = "openinform:stepped-up-at";
    public const string LegacyApiKey = "openinform:legacy-api-key";
}
