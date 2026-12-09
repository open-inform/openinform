using System.Net;
using Microsoft.EntityFrameworkCore;
using OpenInform.Core.Adoption;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Services;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Services.SshHardening;

public sealed class SshHardeningOrchestrator(
    OpenInformDbContext db,
    IDeviceSshConnections connections,
    ISshBootstrapClient bootstrap,
    ISshHardeningProfileResolver profiles,
    ILogger<SshHardeningOrchestrator> logger)
{
    internal const int MaximumCommandOutputCharacters = 64 * 1024;
    internal const int MaximumBackupCharacters = 256 * 1024;

    internal async Task<SshHardeningPreparation> ValidateStartAsync(
        string mac,
        SshHardeningStartRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length > SshHardeningInput.MaximumPasswordLength)
        {
            throw new SshHardeningRequestException("password is required and cannot exceed 1024 characters.", 400);
        }

        var execution = new SshHardeningExecutionRequest
        {
            Password = request.Password,
            RecoveryPublicKey = SshHardeningInput.NormalizePublicKey(request.RecoveryPublicKey, "recoveryPublicKey"),
            ControllerCidr = SshHardeningInput.NormalizeControllerCidr(request.ControllerCidr),
        };
        var preparation = await LoadPreparationAsync(mac, execution, requireValidatedProfile: true, cancellationToken);
        if (string.Equals(preparation.Credential.PublicKey, execution.RecoveryPublicKey, StringComparison.Ordinal))
        {
            throw new SshHardeningRequestException("recoveryPublicKey must be independent of the generated device key.", 400);
        }

        return preparation;
    }

    internal async Task<SshHardeningPlan> GetPlanAsync(
        string mac,
        string? controllerCidr,
        CancellationToken cancellationToken)
    {
        var normalizedCidr = SshHardeningInput.NormalizeControllerCidr(controllerCidr);
        var preparation = await LoadPreparationAsync(mac, execution: null, requireValidatedProfile: false, cancellationToken);
        return new SshHardeningPlan(
            preparation.Profile.Model,
            preparation.Profile.FirmwareVersion,
            normalizedCidr,
            preparation.Profile.HardwareValidated,
            preparation.Profile.SystemCfg.PersistenceValidated,
            SshHardeningSteps.Ordered);
    }

    internal async Task ExecuteAsync(
        int jobId,
        SshHardeningExecutionRequest request,
        CancellationToken cancellationToken)
    {
        var job = await db.SshHardeningJobs
            .Include(j => j.Device)
            .SingleAsync(j => j.Id == jobId, CancellationToken.None);
        var context = new ExecutionContext();
        ISshHardeningDeviceProfile? profile = null;
        SshBootstrapRequest? bootstrapRequest = null;
        try
        {
            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.ValidateRequest, cancellationToken);
            job.StartedAt ??= DateTime.UtcNow;
            var preparation = await LoadPreparationAsync(
                job.Device!.MAC,
                request,
                requireValidatedProfile: true,
                CancellationToken.None);
            profile = preparation.Profile;
            var credential = await connections.GetRequiredCredentialAsync(job.DeviceId, cancellationToken);
            var options = await connections.GetConnectionOptionsAsync(job.DeviceId, cancellationToken);
            ValidateConnectionTarget(
                preparation.Device,
                preparation.Credential,
                credential,
                options,
                request.RecoveryPublicKey);

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.VerifyPasswordAccess, cancellationToken);
            var observation = await bootstrap.ObserveHostKeyAsync(options.Host, options.Port, cancellationToken);
            if (!string.Equals(observation.Algorithm, credential.HostKeyAlgorithm, StringComparison.Ordinal) ||
                !observation.Fingerprint.Equals(options.HostKeyFingerprint))
            {
                throw new InvalidOperationException("The observed SSH host key does not match the device pin.");
            }

            bootstrapRequest = new SshBootstrapRequest(
                options.Host,
                options.Port,
                credential.Username,
                request.Password ?? throw new InvalidOperationException("Password access is no longer available."),
                options.HostKeyFingerprint);
            var rootCheck = await ExecuteBootstrapAsync(bootstrapRequest, DropbearSshCommands.VerifyRoot, cancellationToken);
            if (rootCheck.StandardOutput.Trim() != "0")
            {
                throw new InvalidOperationException("The SSH account is not root-equivalent.");
            }

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.BackupConfiguration, cancellationToken);
            context.Backup = await CaptureBackupAsync(bootstrapRequest, preparation.Profile, cancellationToken);

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.InstallDeviceKey, cancellationToken);
            context.DeviceKeyAttempted = true;
            context.DevicePublicKey = credential.PublicKey;
            await ExecuteBootstrapAsync(
                bootstrapRequest,
                DropbearSshCommands.InstallPublicKey(credential.PublicKey),
                cancellationToken);
            context.DeviceKeyInstalled = true;
            request.Password = null;
            bootstrapRequest = null;

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.VerifyDeviceKey, cancellationToken);
            await VerifyFreshKeyAsync(job.DeviceId, cancellationToken);
            context.KeyVerified = true;

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.InstallRecoveryKey, cancellationToken);
            context.RecoveryKeyAttempted = true;
            context.RecoveryPublicKey = request.RecoveryPublicKey;
            await using (var transport = await connections.ConnectAsync(job.DeviceId, cancellationToken))
            {
                await ExecuteAsync(
                    transport,
                    DropbearSshCommands.InstallPublicKey(request.RecoveryPublicKey),
                    cancellationToken);
            }

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.RestrictFirewall, cancellationToken);
            await using (var transport = await connections.ConnectAsync(job.DeviceId, cancellationToken))
            {
                await ExecuteAsync(transport, DropbearSshCommands.CheckFirewallAbsent("iptables"), cancellationToken);
                await ExecuteAsync(transport, DropbearSshCommands.CheckFirewallAbsent("ip6tables"), cancellationToken);
                context.FirewallAttempted = true;
                foreach (var command in DropbearSshCommands.RestrictFirewall(request.ControllerCidr))
                {
                    await ExecuteAsync(transport, command, cancellationToken);
                }
            }

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.VerifyRestrictedAccess, cancellationToken);
            await VerifyFreshKeyAsync(job.DeviceId, cancellationToken);
            context.FirewallVerified = true;

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.DisablePasswordAndForwarding, cancellationToken);
            context.PasswordDisableAttempted = true;
            await using (var transport = await connections.ConnectAsync(job.DeviceId, cancellationToken))
            {
                foreach (var command in preparation.Profile.SystemCfg.BuildDaemonCommands(hardened: true))
                {
                    await ExecuteAsync(transport, command, cancellationToken);
                }
            }

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.PersistHardening, cancellationToken);
            await using (var transport = await connections.ConnectAsync(job.DeviceId, cancellationToken))
            {
                foreach (var command in preparation.Profile.SystemCfg.BuildPersistenceCommands(hardened: true))
                {
                    await ExecuteAsync(transport, command, cancellationToken);
                }
            }

            await SetStepAsync(job, SshHardeningStates.Running, SshHardeningSteps.VerifyHardenedAccess, cancellationToken);
            await VerifyFreshKeyAsync(job.DeviceId, cancellationToken);
            context.HardenedAccessVerified = true;

            job.State = SshHardeningStates.Succeeded;
            job.CurrentStep = SshHardeningSteps.VerifyHardenedAccess;
            job.FailureReason = null;
            job.Device!.LastPushedSystemCfg = null;
            job.Device.ProvisionPending = false;
            job.Device.ProvisionAckPending = false;
            job.CompletedAt = DateTime.UtcNow;
            job.UpdatedAt = job.CompletedAt.Value;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            var failedStep = job.CurrentStep;
            var canceled = exception is OperationCanceledException && cancellationToken.IsCancellationRequested;
            logger.LogWarning(
                "SSH hardening job {JobId} for device {DeviceId} stopped during {Step} with {ExceptionType}",
                job.Id,
                job.DeviceId,
                failedStep,
                exception.GetType().Name);
            var rollbackSummary = await RollbackAsync(job.DeviceId, profile, bootstrapRequest, context);
            job.State = canceled ? SshHardeningStates.Canceled : SshHardeningStates.Failed;
            job.CurrentStep = failedStep;
            job.FailureReason = $"Stopped during {failedStep}. {rollbackSummary}";
            job.CompletedAt = DateTime.UtcNow;
            job.UpdatedAt = job.CompletedAt.Value;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        finally
        {
            request.Password = null;
        }
    }

    private async Task<SshHardeningPreparation> LoadPreparationAsync(
        string mac,
        SshHardeningExecutionRequest? execution,
        bool requireValidatedProfile,
        CancellationToken cancellationToken)
    {
        if (!MacAddress.TryNormalize(mac, out var normalizedMac))
        {
            throw new SshHardeningRequestException("Invalid MAC address", 400);
        }

        var device = await db.Devices.SingleOrDefaultAsync(d => d.MAC == normalizedMac, cancellationToken)
            ?? throw new SshHardeningRequestException("Device not found.", 404);
        if (device.AdoptedAt is null || device.State != DeviceState.Adopted || device.ReleasePendingAt is not null)
        {
            throw new SshHardeningRequestException("Device must be adopted and not pending release.", 409);
        }

        if (!IPAddress.TryParse(device.IpAddress, out _))
        {
            throw new SshHardeningRequestException("Device has no valid management IP address.", 409);
        }

        var profile = profiles.Find(device)
            ?? throw new SshHardeningRequestException("No Dropbear hardening profile exists for this exact model and firmware.");
        if (requireValidatedProfile && (!profile.HardwareValidated || !profile.SystemCfg.PersistenceValidated))
        {
            throw new SshHardeningRequestException(profile.ValidationStatus);
        }

        var credential = await db.DeviceSshCredentials.AsNoTracking()
            .SingleOrDefaultAsync(c => c.DeviceId == device.Id, cancellationToken)
            ?? throw new SshHardeningRequestException("Generate the per-device SSH credential before hardening.", 409);
        if (credential.RevokedAt is not null)
        {
            throw new SshHardeningRequestException("The device SSH credential is revoked.", 409);
        }

        var normalizedDeviceKey = SshHardeningInput.NormalizePublicKey(credential.PublicKey, "devicePublicKey");
        if (!string.Equals(normalizedDeviceKey, credential.PublicKey, StringComparison.Ordinal))
        {
            throw new SshHardeningRequestException("The stored device public key is not normalized; rotate the credential first.", 409);
        }

        if (string.IsNullOrWhiteSpace(credential.Username) || string.IsNullOrWhiteSpace(credential.HostKeyAlgorithm))
        {
            throw new SshHardeningRequestException("The device SSH credential is incomplete.", 409);
        }

        try
        {
            _ = SshHostKeyFingerprint.Parse(credential.HostKeySha256Fingerprint);
        }
        catch (FormatException)
        {
            throw new SshHardeningRequestException("The device SSH credential has no valid host-key pin.", 409);
        }

        return new SshHardeningPreparation(device, profile, credential, execution);
    }

    private static void ValidateConnectionTarget(
        Device device,
        DeviceSshCredential expectedCredential,
        DeviceSshCredential credential,
        SshTransportOptions options,
        string recoveryPublicKey)
    {
        if (!IPAddress.TryParse(options.Host, out var connectionAddress) ||
            !connectionAddress.Equals(IPAddress.Parse(device.IpAddress!)) ||
            options.Port != 22 ||
            !string.Equals(options.Username, credential.Username, StringComparison.Ordinal) ||
            !string.Equals(credential.PublicKey, expectedCredential.PublicKey, StringComparison.Ordinal) ||
            !string.Equals(credential.HostKeyAlgorithm, expectedCredential.HostKeyAlgorithm, StringComparison.Ordinal) ||
            !string.Equals(credential.HostKeySha256Fingerprint, expectedCredential.HostKeySha256Fingerprint, StringComparison.Ordinal) ||
            credential.HostKeySha256Fingerprint != options.HostKeyFingerprint.Value ||
            credential.PublicKey == recoveryPublicKey)
        {
            throw new InvalidOperationException("The resolved SSH target or credential does not match the validated device state.");
        }
    }

    private async Task<DropbearSshBackup> CaptureBackupAsync(
        SshBootstrapRequest request,
        ISshHardeningDeviceProfile profile,
        CancellationToken cancellationToken)
    {
        var backup = new Dictionary<string, string>(StringComparer.Ordinal);
        var totalCharacters = 0;
        foreach (var command in DropbearSshCommands.BackupCommands.Append(profile.SystemCfg.BackupCommand))
        {
            var result = await ExecuteBootstrapAsync(request, command, cancellationToken);
            totalCharacters = checked(totalCharacters + result.StandardOutput.Length);
            if (totalCharacters > MaximumBackupCharacters)
            {
                throw new InvalidOperationException("The SSH backup exceeded its memory cap.");
            }

            backup.Add(command, result.StandardOutput);
        }

        return new DropbearSshBackup(backup);
    }

    private async Task<SshCommandResult> ExecuteBootstrapAsync(
        SshBootstrapRequest request,
        string command,
        CancellationToken cancellationToken) =>
        ValidateResult(await bootstrap.ExecuteAsync(request, command, cancellationToken));

    private static async Task<SshCommandResult> ExecuteAsync(
        ISshTransport transport,
        string command,
        CancellationToken cancellationToken) =>
        ValidateResult(await transport.ExecuteAsync(command, cancellationToken));

    private static SshCommandResult ValidateResult(SshCommandResult result)
    {
        if (result.ExitCode != 0 ||
            result.StandardOutput.Length > MaximumCommandOutputCharacters ||
            result.StandardError.Length > MaximumCommandOutputCharacters)
        {
            throw new InvalidOperationException("An SSH command failed or exceeded its output cap.");
        }

        return result;
    }

    private async Task VerifyFreshKeyAsync(int deviceId, CancellationToken cancellationToken)
    {
        await using var transport = await connections.ConnectAsync(deviceId, cancellationToken);
        var result = await ExecuteAsync(transport, DropbearSshCommands.VerifyRoot, cancellationToken);
        if (result.StandardOutput.Trim() != "0")
        {
            throw new InvalidOperationException("The keyed SSH account is not root-equivalent.");
        }
    }

    private async Task SetStepAsync(
        SshHardeningJob job,
        string state,
        string step,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        job.State = state;
        job.CurrentStep = step;
        job.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<string> RollbackAsync(
        int deviceId,
        ISshHardeningDeviceProfile? profile,
        SshBootstrapRequest? bootstrapRequest,
        ExecutionContext context)
    {
        if (context.HardenedAccessVerified)
        {
            return "Verified hardening was retained; no rollback was attempted after final verification.";
        }

        if (!context.KeyVerified)
        {
            if (bootstrapRequest is null || !context.DeviceKeyAttempted || context.DevicePublicKey is null)
            {
                return "No device changes required rollback; password authentication was not disabled.";
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await ExecuteBootstrapAsync(
                    bootstrapRequest,
                    DropbearSshCommands.RemovePublicKey(context.DevicePublicKey),
                    timeout.Token);
                return "The partially installed device key was removed; password authentication remains enabled.";
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    "SSH bootstrap rollback for device {DeviceId} stopped with {ExceptionType}",
                    deviceId,
                    exception.GetType().Name);
                return "Bootstrap rollback was incomplete; password authentication remains enabled.";
            }
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var transport = await connections.ConnectAsync(deviceId, timeout.Token);
            if (context.FirewallAttempted && !context.FirewallVerified)
            {
                foreach (var command in DropbearSshCommands.RollbackFirewall())
                {
                    await ExecuteAsync(transport, command, timeout.Token);
                }
            }

            if (context.PasswordDisableAttempted)
            {
                if (profile is null)
                {
                    throw new InvalidOperationException("The hardening profile is unavailable.");
                }

                if (context.Backup is null)
                {
                    throw new InvalidOperationException("The original SSH state is unavailable.");
                }

                foreach (var command in profile.SystemCfg.BuildRollbackCommands(context.Backup))
                {
                    await ExecuteAsync(transport, command, timeout.Token);
                }
            }

            if (context.RecoveryKeyAttempted)
            {
                await ExecuteAsync(
                    transport,
                    DropbearSshCommands.RemovePublicKey(context.RecoveryPublicKey!),
                    timeout.Token);
            }

            if (context.DeviceKeyInstalled)
            {
                await ExecuteAsync(
                    transport,
                    DropbearSshCommands.RemovePublicKey(context.DevicePublicKey!),
                    timeout.Token);
            }

            return context.FirewallVerified
                ? "Password and account rollback completed; the verified firewall restriction was retained."
                : "Best-effort rollback completed; verify access before retrying.";
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "SSH hardening rollback for device {DeviceId} stopped with {ExceptionType}",
                deviceId,
                exception.GetType().Name);
            return "Rollback was incomplete; use the offline recovery key and verify restrictions before retrying.";
        }
    }

    private sealed class ExecutionContext
    {
        public DropbearSshBackup? Backup { get; set; }
        public string? DevicePublicKey { get; set; }
        public string? RecoveryPublicKey { get; set; }
        public bool DeviceKeyAttempted { get; set; }
        public bool RecoveryKeyAttempted { get; set; }
        public bool DeviceKeyInstalled { get; set; }
        public bool KeyVerified { get; set; }
        public bool FirewallAttempted { get; set; }
        public bool FirewallVerified { get; set; }
        public bool PasswordDisableAttempted { get; set; }
        public bool HardenedAccessVerified { get; set; }
    }

    internal sealed record SshHardeningPreparation(
        Device Device,
        ISshHardeningDeviceProfile Profile,
        DeviceSshCredential Credential,
        SshHardeningExecutionRequest? Execution);
}
