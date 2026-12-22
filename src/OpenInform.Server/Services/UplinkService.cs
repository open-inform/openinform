using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Core.Config;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Configuration;

namespace OpenInform.Server.Services;

public sealed record UplinkResult(int StatusCode, string? Error = null, bool Duplicate = false);

public sealed record UplinkConfigurationRequest(
    Guid? BoxId,
    string? InterfaceName,
    string? Apn,
    string? Iccid,
    string? AuthType,
    string? PdpType,
    string? Username,
    string? Password,
    bool Roaming,
    string? FailoverTunnelAddress,
    string? FailoverTunnelNetmask,
    string? RecoveryInformUrl);

public sealed record UplinkModeRequest(string? Mode);

public sealed record UplinkLeaseEvent(
    [property: JsonPropertyName("box_id")] Guid? BoxId,
    [property: JsonPropertyName("interface")] string? Interface,
    [property: JsonPropertyName("address")] string? Address,
    [property: JsonPropertyName("prefix_length")] int? PrefixLength,
    [property: JsonPropertyName("gateway")] string? Gateway,
    [property: JsonPropertyName("event")] string? Event,
    [property: JsonPropertyName("generation")] long? Generation,
    [property: JsonPropertyName("rollback_reason")] string? RollbackReason);

public sealed class UplinkService(
    OpenInformDbContext db,
    IOptions<OpenInformOptions> options,
    IOptions<UplinkOptions> uplinkOptions,
    ProvisionService provision,
    TimeProvider time,
    ILogger<UplinkService> logger)
{
    private static readonly JsonSerializerOptions EventJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<UplinkResult> ConfigureAsync(
        Device device,
        UplinkConfigurationRequest request,
        CancellationToken ct)
    {
        if (!IsU5g(device))
            return new UplinkResult(StatusCodes.Status422UnprocessableEntity, "Device has no U5G configuration profile");
        if (device.ProvisionAckPending)
            return new UplinkResult(StatusCodes.Status409Conflict, "Wait for the current provision acknowledgement");
        if (request.BoxId is null || request.BoxId == Guid.Empty)
            return new UplinkResult(StatusCodes.Status400BadRequest, "An enrolled box is required");
        if (!ValidateConfiguration(request, out var error))
            return new UplinkResult(StatusCodes.Status400BadRequest, error);
        var box = await db.UplinkBoxes.AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == request.BoxId.Value, ct);
        if (box is null)
            return new UplinkResult(StatusCodes.Status404NotFound, "Box not found");
        if (box.DisabledAt is not null)
            return new UplinkResult(StatusCodes.Status409Conflict, "Box is disabled");

        var pairInUse = await db.DeviceUplinks.AnyAsync(
            u => u.BoxId == request.BoxId && u.InterfaceName == request.InterfaceName
                 && u.DeviceId != device.Id, ct);
        if (pairInUse)
            return new UplinkResult(StatusCodes.Status409Conflict,
                "Box and interface are already bound to another device");

        var uplink = await db.DeviceUplinks.SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);
        if (uplink is null)
        {
            uplink = new DeviceUplink
            {
                DeviceId = device.Id,
                BoxId = request.BoxId.Value,
                InterfaceName = request.InterfaceName!,
                DesiredMode = MobileNetworkModes.Failover,
                InformUrl = request.RecoveryInformUrl,
            };
            db.DeviceUplinks.Add(uplink);
        }

        var bindingChanged = uplink.BoxId != request.BoxId.Value
                             || uplink.InterfaceName != request.InterfaceName;
        uplink.BoxId = request.BoxId.Value;
        uplink.InterfaceName = request.InterfaceName!;
        if (bindingChanged)
        {
            uplink.LastGeneration = 0;
            uplink.LeaseAddress = null;
            uplink.LeasePrefixLength = null;
            uplink.LeaseGateway = null;
            uplink.LeaseEvent = null;
            uplink.LastEventBodySha256 = null;
            uplink.InformUrl = request.RecoveryInformUrl;
            uplink.PendingInformUrl = null;
            ClearRollback(uplink);
        }
        uplink.Apn = request.Apn!;
        uplink.Iccid = request.Iccid;
        uplink.AuthType = request.AuthType!;
        uplink.PdpType = request.PdpType!;
        uplink.Username = request.Username;
        uplink.Password = request.Password;
        uplink.Roaming = request.Roaming;
        uplink.FailoverTunnelAddress = request.FailoverTunnelAddress!;
        uplink.FailoverTunnelNetmask = request.FailoverTunnelNetmask!;
        uplink.RecoveryInformUrl = request.RecoveryInformUrl;
        uplink.InformUrl ??= request.RecoveryInformUrl;
        uplink.UpdatedAt = DateTime.UtcNow;

        if (device.AdoptedAt is not null)
            await provision.RecomputeAsync(device, ct);
        await db.SaveChangesAsync(ct);
        return new UplinkResult(StatusCodes.Status200OK);
    }

    public async Task<UplinkResult> RequestModeAsync(Device device, string? mode, CancellationToken ct)
    {
        if (!MobileNetworkModes.IsValid(mode))
            return new UplinkResult(StatusCodes.Status400BadRequest, "Mode must be failover or primary_internet");
        if (!IsU5g(device))
            return new UplinkResult(StatusCodes.Status422UnprocessableEntity, "Device has no U5G configuration profile");
        if (device.AdoptedAt is null)
            return new UplinkResult(StatusCodes.Status409Conflict, "Device is not adopted");
        if (device.ProvisionAckPending)
            return new UplinkResult(StatusCodes.Status409Conflict, "Wait for the current provision acknowledgement");

        var uplink = await db.DeviceUplinks.SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);
        if (uplink is null)
            return new UplinkResult(StatusCodes.Status422UnprocessableEntity, "Configure the uplink before changing mode");
        if (mode == MobileNetworkModes.PrimaryInternet && uplink.RollbackRequired)
            return new UplinkResult(StatusCodes.Status409Conflict,
                "Acknowledge failover and explicitly re-arm before requesting primary_internet");

        uplink.DesiredMode = mode!;
        if (mode == MobileNetworkModes.Failover)
        {
            uplink.InformUrl = uplink.RecoveryInformUrl ?? options.Value.InformUrl;
            uplink.PendingInformUrl = null;
        }
        else
        {
            uplink.RecoveryInformUrl ??= uplink.InformUrl ?? options.Value.InformUrl;
            if (uplink.PendingInformUrl is not null)
            {
                uplink.InformUrl = uplink.PendingInformUrl;
                uplink.PendingInformUrl = null;
            }
        }

        uplink.UpdatedAt = DateTime.UtcNow;
        await provision.RecomputeAsync(device, ct);
        await db.SaveChangesAsync(ct);
        return new UplinkResult(StatusCodes.Status202Accepted);
    }

    public async Task<UplinkResult> RollbackAsync(Device device, CancellationToken ct)
    {
        if (!IsU5g(device))
            return new UplinkResult(StatusCodes.Status422UnprocessableEntity, "Device has no U5G configuration profile");
        var uplink = await db.DeviceUplinks.Include(u => u.Device)
            .SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);
        if (uplink?.Device is null)
            return new UplinkResult(StatusCodes.Status422UnprocessableEntity, "Configure the uplink before rollback");
        await ApplyRollbackAsync(uplink, null, "operator", ct);
        await db.SaveChangesAsync(ct);
        return new UplinkResult(StatusCodes.Status202Accepted);
    }

    public async Task<UplinkResult> RearmAsync(Device device, CancellationToken ct)
    {
        var uplink = await db.DeviceUplinks.SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);
        if (uplink is null)
            return new UplinkResult(StatusCodes.Status422UnprocessableEntity, "Configure the uplink before re-arming");
        if (!uplink.RollbackRequired)
            return new UplinkResult(StatusCodes.Status200OK);
        if (uplink.RollbackState != "acknowledged")
            return new UplinkResult(StatusCodes.Status409Conflict,
                "Failover must be acknowledged before re-arming");
        ClearRollback(uplink);
        uplink.UpdatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return new UplinkResult(StatusCodes.Status200OK);
    }

    public async Task<string?> GetInformUrlAsync(int deviceId, CancellationToken ct)
    {
        var binding = await db.DeviceUplinks.SingleOrDefaultAsync(u => u.DeviceId == deviceId, ct);
        return binding?.InformUrl ?? options.Value.InformUrl;
    }

    public async Task OnProvisionAcknowledgedAsync(Device device, CancellationToken ct)
    {
        var uplink = await db.DeviceUplinks.SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);
        if (uplink is null)
            return;

        if (uplink.RollbackRequired)
        {
            uplink.DesiredMode = MobileNetworkModes.Failover;
            uplink.InformUrl = uplink.RecoveryInformUrl ?? options.Value.InformUrl;
            uplink.PendingInformUrl = null;
            if (uplink.RollbackAwaitingPriorAck)
            {
                uplink.RollbackAwaitingPriorAck = false;
                uplink.RollbackState = "provisioning";
                await provision.RecomputeAsync(device, ct);
            }
            else
            {
                uplink.AcknowledgedMode = MobileNetworkModes.Failover;
                uplink.RollbackState = "acknowledged";
                uplink.RollbackLastError = null;
                uplink.RollbackAcknowledgedAt = time.GetUtcNow().UtcDateTime;
            }
            uplink.UpdatedAt = time.GetUtcNow().UtcDateTime;
            return;
        }

        uplink.AcknowledgedMode = uplink.DesiredMode;
        if (uplink.PendingInformUrl is not null)
        {
            uplink.InformUrl = uplink.PendingInformUrl;
            uplink.PendingInformUrl = null;
            await provision.RecomputeAsync(device, ct);
        }
        uplink.UpdatedAt = DateTime.UtcNow;
    }

    public async Task<UplinkResult> ProcessEventAsync(
        UplinkAuthentication authentication,
        byte[] body,
        CancellationToken ct)
    {
        var deliveryId = authentication.DeliveryId;
        if (!IsValidDeliveryId(deliveryId))
            return new UplinkResult(StatusCodes.Status400BadRequest, "Invalid delivery ID");

        var bodyHash = Convert.ToHexString(SHA256.HashData(body));
        var existingDelivery = await db.UplinkEventDeliveries.AsNoTracking()
            .SingleOrDefaultAsync(d => d.BoxId == authentication.BoxId
                                       && d.DeliveryId == deliveryId, ct);
        if (existingDelivery is not null)
        {
            if (existingDelivery.BodySha256 != bodyHash)
                return new UplinkResult(StatusCodes.Status409Conflict,
                    "Delivery ID was already used for a different event");
            await MarkKeyUsedAsync(authentication, ct);
            await db.SaveChangesAsync(ct);
            return new UplinkResult(StatusCodes.Status200OK, Duplicate: true);
        }

        UplinkLeaseEvent? lease;
        try
        {
            lease = JsonSerializer.Deserialize<UplinkLeaseEvent>(body, EventJsonOptions);
        }
        catch (JsonException)
        {
            return new UplinkResult(StatusCodes.Status400BadRequest, "Invalid lease event JSON");
        }
        if (!HasOnlyEventFields(body))
            return new UplinkResult(StatusCodes.Status400BadRequest, "Event contains an unsupported field");
        if (!TryValidateLease(lease, authentication.BoxId, out var address, out var gateway, out var error))
            return new UplinkResult(StatusCodes.Status400BadRequest, error);

        var uplink = await db.DeviceUplinks.Include(u => u.Device)
            .SingleOrDefaultAsync(u => u.BoxId == authentication.BoxId
                                       && u.InterfaceName == lease!.Interface, ct);
        if (uplink?.Device is null)
            return new UplinkResult(StatusCodes.Status404NotFound,
                "No device is bound to this box and interface");

        if (lease!.Generation < uplink.LastGeneration)
            return new UplinkResult(StatusCodes.Status409Conflict, "Lease generation is stale");
        if (lease.Generation == uplink.LastGeneration
            && uplink.LastEventBodySha256 is not null
            && uplink.LastEventBodySha256 != bodyHash)
        {
            return new UplinkResult(StatusCodes.Status409Conflict,
                "Generation conflicts with the recorded event");
        }

        uplink.LastGeneration = lease.Generation!.Value;
        uplink.LeaseAddress = address.ToString();
        uplink.LeasePrefixLength = lease.PrefixLength;
        uplink.LeaseGateway = gateway.ToString();
        uplink.LeaseEvent = lease.Event;
        uplink.LastEventBodySha256 = bodyHash;
        uplink.UpdatedAt = time.GetUtcNow().UtcDateTime;

        if (lease.Event == "rollback")
        {
            await ApplyRollbackAsync(uplink, lease.Generation, lease.RollbackReason!, ct);
        }
        else if (lease.Event is "acquired" or "renewed")
        {
            if (!TryBuildInformUrl(options.Value.InformUrl, address, out var informUrl))
                return new UplinkResult(StatusCodes.Status503ServiceUnavailable,
                    "OpenInform:InformUrl is not a valid HTTP URL");

            if (!uplink.RollbackRequired && uplink.InformUrl != informUrl)
            {
                if (uplink.Device.ProvisionAckPending)
                {
                    uplink.PendingInformUrl = informUrl;
                }
                else
                {
                    uplink.InformUrl = informUrl;
                    uplink.PendingInformUrl = null;
                    await provision.RecomputeAsync(uplink.Device, ct);
                }
            }
        }
        else
        {
            uplink.PendingInformUrl = null;
        }

        db.UplinkEventDeliveries.Add(new UplinkEventDelivery
        {
            BoxId = authentication.BoxId,
            KeyId = authentication.KeyId,
            DeliveryId = deliveryId,
            InterfaceName = uplink.InterfaceName,
            BodySha256 = bodyHash,
            Generation = uplink.LastGeneration,
            ReceivedAt = time.GetUtcNow().UtcDateTime,
        });
        await MarkKeyUsedAsync(authentication, ct);
        await db.SaveChangesAsync(ct);
        return new UplinkResult(StatusCodes.Status200OK);
    }

    public async Task MarkRollbackTimeoutsAsync(CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Clamp(uplinkOptions.Value.RollbackTimeoutSeconds, 30, 86400));
        var cutoff = time.GetUtcNow().UtcDateTime - timeout;
        var expired = await db.DeviceUplinks.Where(u => u.RollbackRequired
            && u.RollbackState != "acknowledged"
            && u.RollbackState != "attention_required"
            && u.RollbackRequestedAt != null
            && u.RollbackRequestedAt <= cutoff).ToListAsync(ct);
        foreach (var uplink in expired)
        {
            uplink.RollbackState = "attention_required";
            uplink.RollbackLastError = "Failover was not acknowledged before the rollback timeout";
            uplink.UpdatedAt = time.GetUtcNow().UtcDateTime;
            logger.LogCritical(
                "U5G rollback for device {DeviceId} on box {BoxId} requires attention: {Reason}",
                uplink.DeviceId, uplink.BoxId, uplink.RollbackReason);
        }
        if (expired.Count > 0)
            await db.SaveChangesAsync(ct);
    }

    private async Task ApplyRollbackAsync(
        DeviceUplink uplink,
        long? generation,
        string reason,
        CancellationToken ct)
    {
        var device = uplink.Device!;
        uplink.RollbackRequired = true;
        uplink.RollbackAwaitingPriorAck = device.ProvisionAckPending;
        uplink.RollbackGeneration = generation;
        uplink.RollbackReason = reason;
        uplink.RollbackState = "requested";
        uplink.RollbackLastError = null;
        uplink.RollbackRequestedAt = time.GetUtcNow().UtcDateTime;
        uplink.RollbackAcknowledgedAt = null;
        uplink.DesiredMode = MobileNetworkModes.Failover;
        uplink.InformUrl = uplink.RecoveryInformUrl ?? options.Value.InformUrl;
        uplink.PendingInformUrl = null;
        await db.SaveChangesAsync(ct);

        if (device.AdoptedAt is null)
        {
            uplink.RollbackState = "attention_required";
            uplink.RollbackLastError = "Device is not adopted; failover recovery cannot be queued";
            logger.LogCritical("U5G rollback for unadopted device {DeviceId} requires attention", device.Id);
        }
        else if (uplink.RollbackAwaitingPriorAck)
        {
            uplink.RollbackState = "waiting_for_prior_ack";
        }
        else
        {
            uplink.RollbackState = "provisioning";
            await provision.RecomputeAsync(device, ct);
        }
        uplink.UpdatedAt = time.GetUtcNow().UtcDateTime;
    }

    private async Task MarkKeyUsedAsync(UplinkAuthentication authentication, CancellationToken ct)
    {
        var key = await db.UplinkBoxKeys.SingleAsync(
            k => k.BoxId == authentication.BoxId && k.KeyId == authentication.KeyId, ct);
        key.LastUsedAt = time.GetUtcNow().UtcDateTime;
    }

    private static void ClearRollback(DeviceUplink uplink)
    {
        uplink.RollbackRequired = false;
        uplink.RollbackAwaitingPriorAck = false;
        uplink.RollbackGeneration = null;
        uplink.RollbackReason = null;
        uplink.RollbackState = "";
        uplink.RollbackLastError = null;
        uplink.RollbackRequestedAt = null;
        uplink.RollbackAcknowledgedAt = null;
    }

    private static bool IsU5g(Device device)
    {
        var profile = DeviceModelProfile.ForModel(device.ModelDisplay) ?? DeviceModelProfile.ForModel(device.Model);
        return profile?.Kind == DeviceModelKind.MobileBroadband;
    }

    private static bool ValidateConfiguration(UplinkConfigurationRequest request, out string? error)
    {
        if (request.InterfaceName is null || !Regex.IsMatch(request.InterfaceName, "^[A-Za-z][A-Za-z0-9_.-]{0,14}$"))
        {
            error = "Interface name is invalid";
            return false;
        }
        if (!ValidCfgValue(request.Apn, 128, required: true)
            || !ValidCfgValue(request.AuthType, 32, required: true)
            || !ValidCfgValue(request.Username, 256, required: false)
            || !ValidCfgValue(request.Password, 256, required: false))
        {
            error = "Mobile profile contains an invalid value";
            return false;
        }
        if (request.PdpType is not ("IPv4" or "IPv6" or "IPv4v6"))
        {
            error = "PDP type must be IPv4, IPv6, or IPv4v6";
            return false;
        }
        if (request.Iccid is not null
            && (request.Iccid.Length is < 18 or > 22 || request.Iccid.Any(c => c is < '0' or > '9')))
        {
            error = "ICCID must contain 18 to 22 digits";
            return false;
        }
        if (!TryIPv4(request.FailoverTunnelAddress, out _) || !TryIPv4Mask(request.FailoverTunnelNetmask))
        {
            error = "Failover requires a valid IPv4 tunnel address and contiguous netmask";
            return false;
        }
        if (!TryValidateInformUrl(request.RecoveryInformUrl))
        {
            error = "Recovery inform URL must be an absolute HTTP URL ending in /inform";
            return false;
        }
        error = null;
        return true;
    }

    private static bool ValidCfgValue(string? value, int maxLength, bool required) =>
        (!required || !string.IsNullOrWhiteSpace(value))
        && (value is null || value.Length <= maxLength && !value.Any(c => c is '\r' or '\n' or '\0'));

    private static bool TryValidateInformUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttp
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment)
        && uri.AbsolutePath.TrimEnd('/') == "/inform";

    private static bool TryBuildInformUrl(string? template, IPAddress address, out string? informUrl)
    {
        informUrl = null;
        if (!TryValidateInformUrl(template))
            return false;
        var builder = new UriBuilder(template!) { Host = address.ToString() };
        informUrl = builder.Uri.AbsoluteUri;
        return true;
    }

    private static bool HasOnlyEventFields(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.EnumerateObject().All(p => p.Name is
                       "box_id" or "interface" or "address" or "prefix_length"
                       or "gateway" or "event" or "generation" or "rollback_reason");
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryValidateLease(
        UplinkLeaseEvent? lease,
        Guid expectedBoxId,
        out IPAddress address,
        out IPAddress gateway,
        out string? error)
    {
        address = IPAddress.None;
        gateway = IPAddress.None;
        error = null;
        if (lease?.BoxId != expectedBoxId)
        {
            error = "Event box_id does not match the authenticated box";
            return false;
        }
        if (lease.Interface is null || !Regex.IsMatch(lease.Interface, "^[A-Za-z][A-Za-z0-9_.-]{0,14}$"))
        {
            error = "Interface name is invalid";
            return false;
        }
        if (lease.Event is not ("acquired" or "renewed" or "expired" or "rollback")
            || lease.Generation is null or <= 0)
        {
            error = "Event must be acquired, renewed, expired, or rollback with a positive generation";
            return false;
        }
        if (lease.Event == "rollback"
            && lease.RollbackReason is not ("confirmation_timeout" or "health_check_failed" or "stage_failed" or "operator"))
        {
            error = "Rollback requires a supported rollback_reason";
            return false;
        }
        if (lease.Event != "rollback" && lease.RollbackReason is not null)
        {
            error = "rollback_reason is only valid for rollback events";
            return false;
        }
        if (!IPAddress.TryParse(lease.Address, out address!) || !IPAddress.TryParse(lease.Gateway, out gateway!)
            || IPAddress.IsLoopback(address) || IPAddress.IsLoopback(gateway)
            || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
            || gateway.Equals(IPAddress.Any) || gateway.Equals(IPAddress.IPv6Any)
            || address.AddressFamily != gateway.AddressFamily)
        {
            error = "Lease address and gateway must be valid addresses in the same family";
            return false;
        }
        var maxPrefix = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (lease.PrefixLength is null || lease.PrefixLength < 0 || lease.PrefixLength > maxPrefix)
        {
            error = "Prefix length is invalid for the address family";
            return false;
        }
        return true;
    }

    private static bool TryIPv4(string? value, out IPAddress address) =>
        IPAddress.TryParse(value, out address!) && address.AddressFamily == AddressFamily.InterNetwork;

    private static bool TryIPv4Mask(string? value)
    {
        if (!TryIPv4(value, out var mask))
            return false;
        var sawZero = false;
        foreach (var b in mask.GetAddressBytes())
        {
            for (var bit = 7; bit >= 0; bit--)
            {
                var set = (b & (1 << bit)) != 0;
                if (set && sawZero)
                    return false;
                sawZero |= !set;
            }
        }
        return true;
    }

    private static bool IsValidDeliveryId(string value) =>
        value.Length is > 0 and <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');
}
