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
    [property: JsonPropertyName("interface")] string? Interface,
    [property: JsonPropertyName("address")] string? Address,
    [property: JsonPropertyName("prefix_length")] int? PrefixLength,
    [property: JsonPropertyName("gateway")] string? Gateway,
    [property: JsonPropertyName("event")] string? Event,
    [property: JsonPropertyName("generation")] long? Generation);

public sealed class UplinkService(
    OpenInformDbContext db,
    IOptions<OpenInformOptions> options,
    ProvisionService provision)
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
        if (!ValidateConfiguration(request, out var error))
            return new UplinkResult(StatusCodes.Status400BadRequest, error);

        var uplink = await db.DeviceUplinks.SingleOrDefaultAsync(u => u.DeviceId == device.Id, ct);
        if (uplink is null
            && await db.DeviceUplinks.AnyAsync(u => u.InterfaceName == request.InterfaceName, ct))
        {
            return new UplinkResult(StatusCodes.Status409Conflict, "Interface is already bound to another device");
        }

        if (uplink is null)
        {
            uplink = new DeviceUplink
            {
                DeviceId = device.Id,
                InterfaceName = request.InterfaceName!,
                DesiredMode = MobileNetworkModes.Failover,
                InformUrl = request.RecoveryInformUrl,
            };
            db.DeviceUplinks.Add(uplink);
        }
        else if (uplink.InterfaceName != request.InterfaceName
                 && await db.DeviceUplinks.AnyAsync(u => u.InterfaceName == request.InterfaceName, ct))
        {
            return new UplinkResult(StatusCodes.Status409Conflict, "Interface is already bound to another device");
        }

        var interfaceChanged = uplink.InterfaceName != request.InterfaceName;
        uplink.InterfaceName = request.InterfaceName!;
        if (interfaceChanged)
        {
            uplink.LastGeneration = 0;
            uplink.LeaseAddress = null;
            uplink.LeasePrefixLength = null;
            uplink.LeaseGateway = null;
            uplink.LeaseEvent = null;
            uplink.InformUrl = request.RecoveryInformUrl;
            uplink.PendingInformUrl = null;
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

    public Task<UplinkResult> RollbackAsync(Device device, CancellationToken ct) =>
        RequestModeAsync(device, MobileNetworkModes.Failover, ct);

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

        uplink.AcknowledgedMode = uplink.DesiredMode;
        if (uplink.PendingInformUrl is not null)
        {
            uplink.InformUrl = uplink.PendingInformUrl;
            uplink.PendingInformUrl = null;
            await provision.RecomputeAsync(device, ct);
        }
        uplink.UpdatedAt = DateTime.UtcNow;
    }

    public async Task<UplinkResult> ProcessEventAsync(string deliveryId, byte[] body, CancellationToken ct)
    {
        if (!IsValidDeliveryId(deliveryId))
            return new UplinkResult(StatusCodes.Status400BadRequest, "Invalid delivery ID");

        var bodyHash = Convert.ToHexString(SHA256.HashData(body));
        var existingDelivery = await db.UplinkEventDeliveries.AsNoTracking()
            .SingleOrDefaultAsync(d => d.DeliveryId == deliveryId, ct);
        if (existingDelivery is not null)
        {
            return existingDelivery.BodySha256 == bodyHash
                ? new UplinkResult(StatusCodes.Status200OK, Duplicate: true)
                : new UplinkResult(StatusCodes.Status409Conflict, "Delivery ID was already used for a different event");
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
        if (!TryValidateLease(lease, out var address, out var gateway, out var error))
            return new UplinkResult(StatusCodes.Status400BadRequest, error);

        var uplink = await db.DeviceUplinks.Include(u => u.Device)
            .SingleOrDefaultAsync(u => u.InterfaceName == lease!.Interface, ct);
        if (uplink?.Device is null)
            return new UplinkResult(StatusCodes.Status404NotFound, "No device is bound to this interface");

        if (lease!.Generation < uplink.LastGeneration)
            return new UplinkResult(StatusCodes.Status409Conflict, "Lease generation is stale");
        if (lease.Generation == uplink.LastGeneration && uplink.LeaseAddress is not null
            && (uplink.LeaseAddress != address.ToString()
                || uplink.LeasePrefixLength != lease.PrefixLength
                || uplink.LeaseGateway != gateway.ToString()))
        {
            return new UplinkResult(StatusCodes.Status409Conflict, "Generation conflicts with the recorded lease");
        }

        uplink.LastGeneration = lease.Generation!.Value;
        uplink.LeaseAddress = address.ToString();
        uplink.LeasePrefixLength = lease.PrefixLength;
        uplink.LeaseGateway = gateway.ToString();
        uplink.LeaseEvent = lease.Event;
        uplink.UpdatedAt = DateTime.UtcNow;

        if (lease.Event is "acquired" or "renewed")
        {
            if (!TryBuildInformUrl(options.Value.InformUrl, address, out var informUrl))
                return new UplinkResult(StatusCodes.Status503ServiceUnavailable, "OpenInform:InformUrl is not a valid HTTP URL");

            if (uplink.InformUrl != informUrl)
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
            DeliveryId = deliveryId,
            InterfaceName = uplink.InterfaceName,
            BodySha256 = bodyHash,
            Generation = uplink.LastGeneration,
            ReceivedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        return new UplinkResult(StatusCodes.Status200OK);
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

    private static bool TryValidateLease(
        UplinkLeaseEvent? lease,
        out IPAddress address,
        out IPAddress gateway,
        out string? error)
    {
        address = IPAddress.None;
        gateway = IPAddress.None;
        error = null;
        if (lease?.Interface is null || !Regex.IsMatch(lease.Interface, "^[A-Za-z][A-Za-z0-9_.-]{0,14}$"))
        {
            error = "Interface name is invalid";
            return false;
        }
        if (lease.Event is not ("acquired" or "renewed" or "expired") || lease.Generation is null or <= 0)
        {
            error = "Event must be acquired, renewed, or expired with a positive generation";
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
