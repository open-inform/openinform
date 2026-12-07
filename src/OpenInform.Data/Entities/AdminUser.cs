namespace OpenInform.Data.Entities;

public class AdminUser
{
    public int Id { get; set; }
    public string Username { get; set; } = "";

    // BCrypt password hash (controller-side auth).
    public string PasswordHashBc { get; set; } = "";

    // SHA-512 crypt ($6$...) hash as pushed to devices in system_cfg
    // users.N.password. Set alongside PasswordHashBc when the password is
    // created/changed; null users are skipped by the system_cfg builder.
    public string? PasswordHashCrypt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
}
