using OpenInform.Core.Adoption;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Services;

/// <summary>
/// Maps between the persisted <see cref="Device"/> row and the
/// <see cref="DeviceRecord"/> the adoption state machine works on. The DB
/// enum has no InformError state, so a rejected default-key inform surfaces
/// as Pending (still awaiting an admin Adopt); Disconnected is an adopted
/// device that is currently offline and maps back to Adopted.
/// </summary>
public static class DeviceRecordMapper
{
    public static DeviceRecord ToRecord(Device device, AdoptionIntentStore intents)
    {
        var record = new DeviceRecord(device.MAC)
        {
            State = device.State switch
            {
                DeviceState.Adopting => AdoptionState.Adopting,
                DeviceState.Adopted or DeviceState.Disconnected => AdoptionState.Adopted,
                _ => AdoptionState.Pending,
            },
            AdoptManual = intents.TryGetDeadline(device.MAC, out var deadline),
            AdoptingDeadline = deadline,
            DesiredAuthKey = device.AuthkeyHex,
            ExpectedCfgVersion = device.CfgVersion,
            ProvisionAckInFlight = device.ProvisionAckPending,
            AdoptionCompleted = device.AdoptedAt is not null,
        };
        if (device.AuthkeyHex is not null)
            record.AuthKeys.Add(device.AuthkeyHex);
        return record;
    }

    public static void ApplyToEntity(DeviceRecord record, Device device, DateTime utcNow)
    {
        device.State = record.State switch
        {
            AdoptionState.Adopting => DeviceState.Adopting,
            AdoptionState.Adopted => DeviceState.Adopted,
            _ => DeviceState.Pending,
        };
        if (record.DesiredAuthKey is not null)
            device.AuthkeyHex = record.DesiredAuthKey;
        if (record.ExpectedCfgVersion is not null)
            device.CfgVersion = record.ExpectedCfgVersion;
        if (record.AdoptionCompleted && device.AdoptedAt is null)
            device.AdoptedAt = utcNow;
    }
}
