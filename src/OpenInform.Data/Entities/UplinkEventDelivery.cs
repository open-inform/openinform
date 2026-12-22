namespace OpenInform.Data.Entities;

public class UplinkEventDelivery
{
    public Guid BoxId { get; set; }
    public UplinkBox? Box { get; set; }
    public string KeyId { get; set; } = "";
    public string DeliveryId { get; set; } = "";
    public string InterfaceName { get; set; } = "";
    public string BodySha256 { get; set; } = "";
    public long Generation { get; set; }
    public DateTime ReceivedAt { get; set; }
}
