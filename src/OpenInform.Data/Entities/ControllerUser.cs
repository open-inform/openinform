using System.Text.Json.Serialization;

namespace OpenInform.Data.Entities;

public static class ControllerUserRoles
{
    public const string Viewer = "Viewer";
    public const string Operator = "Operator";
    public const string SecurityAdmin = "SecurityAdmin";
}

public class ControllerUser
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    [JsonIgnore]
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = ControllerUserRoles.Viewer;

    // Protected with the controller's credential-protection service.
    [JsonIgnore]
    public string? ProtectedTotpSecret { get; set; }
    public bool TotpEnabled { get; set; }
    public long? LastUsedTotpStep { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime? DisabledAt { get; set; }
}
