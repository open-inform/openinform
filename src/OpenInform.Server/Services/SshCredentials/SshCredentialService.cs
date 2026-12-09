using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;
using OpenInform.Server.Ssh;
using Renci.SshNet.Common;

namespace OpenInform.Server.Services.SshCredentials;

public sealed class SshCredentialService
{
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> DeviceLocks = new();

    private readonly OpenInformDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly ISshBootstrapClient _bootstrap;

    public SshCredentialService(
        OpenInformDbContext db,
        ISecretProtector protector,
        ISshBootstrapClient bootstrap)
    {
        _db = db;
        _protector = protector;
        _bootstrap = bootstrap;
    }

    public async Task<SshHostKeyObservation> ObserveAsync(string mac, CancellationToken cancellationToken)
    {
        var device = await GetDeviceAsync(mac, cancellationToken);
        try
        {
            return await _bootstrap.ObserveHostKeyAsync(device.IpAddress!, 22, cancellationToken);
        }
        catch (Exception exception) when (IsRemoteFailure(exception, cancellationToken))
        {
            throw new SshCredentialException(
                "The device SSH host key could not be observed.",
                StatusCodes.Status502BadGateway);
        }
    }

    public async Task<SshCredentialStatus> CreateAsync(
        string mac,
        CreateSshCredentialRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        var device = await GetDeviceAsync(mac, cancellationToken);
        var deviceLock = DeviceLocks.GetOrAdd(device.Id, _ => new SemaphoreSlim(1, 1));
        await deviceLock.WaitAsync(cancellationToken);
        try
        {
            var credential = await _db.DeviceSshCredentials.SingleOrDefaultAsync(
                item => item.DeviceId == device.Id,
                cancellationToken);
            if (credential is { RevokedAt: null })
            {
                throw new SshCredentialException(
                    "An active SSH credential already exists for this device.",
                    StatusCodes.Status409Conflict);
            }

            var fingerprint = ParseFingerprint(request.HostKeySha256Fingerprint);
            var generated = SshKeyPairGenerator.Generate();
            var bootstrapRequest = new SshBootstrapRequest(
                device.IpAddress!,
                22,
                request.Username,
                request.BootstrapPassword,
                fingerprint);
            SshCommandResult result;
            try
            {
                result = await _bootstrap.ExecuteAsync(
                    bootstrapRequest,
                    BuildInstallCommand(generated.PublicKeyOpenSsh),
                    cancellationToken);
            }
            catch (Exception exception) when (IsRemoteFailure(exception, cancellationToken))
            {
                throw new SshCredentialException(
                    "The device SSH credential could not be installed; existing access was not changed.",
                    StatusCodes.Status502BadGateway);
            }

            if (result.ExitCode != 0)
            {
                throw new SshCredentialException(
                    $"The device rejected SSH key installation with exit status {result.ExitCode?.ToString() ?? "unknown"}; existing access was not changed.",
                    StatusCodes.Status502BadGateway);
            }

            var now = DateTime.UtcNow;
            if (credential is null)
            {
                credential = new DeviceSshCredential
                {
                    DeviceId = device.Id,
                    CreatedAt = now,
                };
                _db.DeviceSshCredentials.Add(credential);
            }
            else
            {
                credential.RotatedAt = now;
            }

            credential.Username = request.Username;
            credential.ProtectedPrivateKey = _protector.Protect(generated.PrivateKeyOpenSsh);
            credential.PublicKey = generated.PublicKeyOpenSsh;
            credential.HostKeyAlgorithm = request.HostKeyAlgorithm;
            credential.HostKeySha256Fingerprint = fingerprint.Value;
            credential.UpdatedAt = now;
            credential.LastUsedAt = null;
            credential.RevokedAt = null;
            await _db.SaveChangesAsync(cancellationToken);
            return ToStatus(credential);
        }
        finally
        {
            deviceLock.Release();
        }
    }

    public async Task<SshCredentialStatus> GetAsync(string mac, CancellationToken cancellationToken)
    {
        var device = await GetDeviceAsync(mac, cancellationToken);
        var credential = await _db.DeviceSshCredentials.AsNoTracking().SingleOrDefaultAsync(
            item => item.DeviceId == device.Id,
            cancellationToken);
        return credential is null
            ? throw new SshCredentialException("No SSH credential exists for this device.", StatusCodes.Status404NotFound)
            : ToStatus(credential);
    }

    public async Task<SshCredentialStatus> RevokeAsync(string mac, CancellationToken cancellationToken)
    {
        var device = await GetDeviceAsync(mac, cancellationToken);
        var deviceLock = DeviceLocks.GetOrAdd(device.Id, _ => new SemaphoreSlim(1, 1));
        await deviceLock.WaitAsync(cancellationToken);
        try
        {
            var credential = await _db.DeviceSshCredentials.SingleOrDefaultAsync(
                item => item.DeviceId == device.Id,
                cancellationToken);
            if (credential is null)
            {
                throw new SshCredentialException(
                    "No SSH credential exists for this device.",
                    StatusCodes.Status404NotFound);
            }

            if (credential.RevokedAt is null)
            {
                credential.RevokedAt = DateTime.UtcNow;
                credential.UpdatedAt = credential.RevokedAt.Value;
                await _db.SaveChangesAsync(cancellationToken);
            }

            return ToStatus(credential);
        }
        finally
        {
            deviceLock.Release();
        }
    }

    private async Task<Device> GetDeviceAsync(string mac, CancellationToken cancellationToken)
    {
        var normalized = DeviceMac.Normalize(mac);
        var device = await _db.Devices.SingleOrDefaultAsync(
            item => item.MAC == normalized,
            cancellationToken);
        if (device is null)
        {
            throw new SshCredentialException("Device not found.", StatusCodes.Status404NotFound);
        }

        if (!System.Net.IPAddress.TryParse(device.IpAddress!, out _))
        {
            throw new SshCredentialException(
                "The device has no valid management IP address.",
                StatusCodes.Status409Conflict);
        }

        return device;
    }

    private static SshHostKeyFingerprint ParseFingerprint(string value)
    {
        try
        {
            return SshHostKeyFingerprint.Parse(value);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            throw new SshCredentialException(
                "A valid SHA-256 host-key fingerprint is required.",
                StatusCodes.Status400BadRequest);
        }
    }

    private static void ValidateRequest(CreateSshCredentialRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > 64 ||
            !request.Username.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-') ||
            !char.IsAsciiLetterOrDigit(request.Username[0]))
        {
            throw new SshCredentialException("The SSH username is invalid.", StatusCodes.Status400BadRequest);
        }

        if (string.IsNullOrWhiteSpace(request.HostKeyAlgorithm) || request.HostKeyAlgorithm.Length > 64 ||
            !request.HostKeyAlgorithm.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '@'))
        {
            throw new SshCredentialException("The SSH host-key algorithm is invalid.", StatusCodes.Status400BadRequest);
        }

        if (string.IsNullOrEmpty(request.BootstrapPassword) || request.BootstrapPassword.Length > 1024)
        {
            throw new SshCredentialException(
                "A one-shot bootstrap password of at most 1024 characters is required.",
                StatusCodes.Status400BadRequest);
        }
    }

    private static string BuildInstallCommand(string publicKey) =>
        "set -eu; umask 077; home=${HOME:-/root}; " +
        "mkdir -p \"$home/.ssh\"; chmod 700 \"$home/.ssh\"; " +
        "touch \"$home/.ssh/authorized_keys\"; chmod 600 \"$home/.ssh/authorized_keys\"; " +
        $"grep -qxF '{publicKey}' \"$home/.ssh/authorized_keys\" || " +
        $"printf '%s\\n' '{publicKey}' >> \"$home/.ssh/authorized_keys\"";

    private static bool IsRemoteFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && exception is
            SshException or SocketException or IOException or TimeoutException or OperationCanceledException or CryptographicException;

    private static SshCredentialStatus ToStatus(DeviceSshCredential credential) => new(
        credential.Username,
        credential.PublicKey,
        credential.HostKeyAlgorithm,
        credential.HostKeySha256Fingerprint,
        credential.CreatedAt,
        credential.UpdatedAt,
        credential.LastUsedAt,
        credential.RotatedAt,
        credential.RevokedAt,
        credential.RevokedAt is null);
}
