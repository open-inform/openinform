namespace OpenInform.Data.Entities;

public class UplinkBox
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string EventUrl { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? DisabledAt { get; set; }

    public List<UplinkBoxKey> Keys { get; set; } = [];
}
