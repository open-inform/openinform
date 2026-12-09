using System.Text.Json.Serialization;

namespace OpenInform.Data.Entities;

public class DeviceSshCredential
{
    public int Id { get; set; }
    public int DeviceId { get; set; }
    public Device? Device { get; set; }

    public string Username { get; set; } = "";

    // Protected with the controller's credential-protection service.
    [JsonIgnore]
    public string ProtectedPrivateKey { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string HostKeyAlgorithm { get; set; } = "";
    public string HostKeySha256Fingerprint { get; set; } = "";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RotatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
