namespace OpenInform.Data.Entities;

public class UplinkBoxKey
{
    public int Id { get; set; }
    public Guid BoxId { get; set; }
    public UplinkBox? Box { get; set; }

    public string KeyId { get; set; } = "";
    public string ProtectedSecret { get; set; } = "";
    public string State { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
