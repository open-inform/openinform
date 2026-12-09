using OpenInform.Server.Services.SshHardening;

namespace OpenInform.Server.Tests;

public sealed class SshHardeningOrchestratorTests
{
    [Fact]
    public async Task Success_UsesOneShotPasswordThenVerifiesEverySecurityBoundaryWithFreshKeys()
    {
        using var fixture = new SshHardeningTestFixture();

        await fixture.RunAsync();

        Assert.Equal(SshHardeningStates.Succeeded, fixture.Job.State);
        Assert.Equal(SshHardeningSteps.VerifyHardenedAccess, fixture.Job.CurrentStep);
        Assert.Null(fixture.Job.FailureReason);
        Assert.NotNull(fixture.Job.CompletedAt);
        Assert.Equal(7, fixture.Connections.ConnectCount);
        Assert.Null(fixture.Execution.Password);
        Assert.True(fixture.Bootstrap.PasswordWasSupplied);
        Assert.Equal(SshHardeningTestFixture.RecoveryPublicKey, fixture.Job.RecoveryPublicKey);
        Assert.Contains(fixture.Bootstrap.Commands, command => command.Contains(SshHardeningTestFixture.DevicePublicKey, StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Bootstrap.Commands, command => command.Contains(SshHardeningTestFixture.RecoveryPublicKey, StringComparison.Ordinal));
        Assert.Contains(fixture.Connections.Commands, command => command.Contains(SshHardeningTestFixture.RecoveryPublicKey, StringComparison.Ordinal));
        Assert.Contains(fixture.Connections.Commands, command => command.Contains("-s 192.0.2.10/32", StringComparison.Ordinal));
        Assert.Contains("/usr/sbin/dropbear -s -j -k -D", fixture.Connections.Commands);
        Assert.Contains("persist-True", fixture.Connections.Commands);
        Assert.DoesNotContain(fixture.Connections.Commands, command => command.Contains("test-password", StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Bootstrap.Commands, command => command.Contains("test-password", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("password", SshHardeningSteps.VerifyPasswordAccess)]
    [InlineData("backup", SshHardeningSteps.BackupConfiguration)]
    [InlineData("install-device", SshHardeningSteps.InstallDeviceKey)]
    [InlineData("verify-device", SshHardeningSteps.VerifyDeviceKey)]
    [InlineData("install-recovery", SshHardeningSteps.InstallRecoveryKey)]
    [InlineData("firewall", SshHardeningSteps.RestrictFirewall)]
    [InlineData("verify-restricted", SshHardeningSteps.VerifyRestrictedAccess)]
    [InlineData("disable-password", SshHardeningSteps.DisablePasswordAndForwarding)]
    [InlineData("persist", SshHardeningSteps.PersistHardening)]
    [InlineData("verify-hardened", SshHardeningSteps.VerifyHardenedAccess)]
    public async Task Failures_RecordSanitizedStageAndDiscardPassword(string failure, string expectedStep)
    {
        using var fixture = new SshHardeningTestFixture();
        ConfigureFailure(fixture, failure);

        await fixture.RunAsync();

        Assert.Equal(SshHardeningStates.Failed, fixture.Job.State);
        Assert.Equal(expectedStep, fixture.Job.CurrentStep);
        Assert.StartsWith($"Stopped during {expectedStep}.", fixture.Job.FailureReason);
        Assert.DoesNotContain("raw-device-error", fixture.Job.FailureReason);
        Assert.DoesNotContain("test-password", fixture.Job.FailureReason);
        Assert.Null(fixture.Execution.Password);
        Assert.NotNull(fixture.Job.CompletedAt);
        Assert.DoesNotContain(fixture.Connections.Commands, command => command.Contains("raw-device-error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailureBeforeKeyVerification_DoesNotAttemptRollbackOrDisablePassword()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Connections.FailConnectAt = 1;

        await fixture.RunAsync();

        Assert.Equal(SshHardeningSteps.VerifyDeviceKey, fixture.Job.CurrentStep);
        Assert.Equal(1, fixture.Connections.ConnectCount);
        Assert.Empty(fixture.Connections.Commands);
        Assert.Contains("password authentication was not disabled", fixture.Job.FailureReason);
    }

    [Fact]
    public async Task FirewallFailure_RemovesOnlyTheNewChainsAndLeavesPasswordAccessEnabled()
    {
        using var fixture = new SshHardeningTestFixture();
        ConfigureFailure(fixture, "firewall");

        await fixture.RunAsync();

        Assert.Contains(fixture.Connections.Commands, command => command.StartsWith("iptables -D INPUT", StringComparison.Ordinal));
        Assert.Contains(fixture.Connections.Commands, command => command.StartsWith("ip6tables -D INPUT", StringComparison.Ordinal));
        Assert.Contains(fixture.Connections.Commands, command => command.Contains($"sed -i '\\|^{SshHardeningTestFixture.DevicePublicKey}$|d'", StringComparison.Ordinal));
        Assert.DoesNotContain("/usr/sbin/dropbear -s -j -k -D", fixture.Connections.Commands);
        Assert.DoesNotContain("/usr/sbin/dropbear -D", fixture.Connections.Commands);
    }

    [Theory]
    [InlineData("disable-password")]
    [InlineData("persist")]
    [InlineData("verify-hardened")]
    public async Task FailureAfterFirewallVerification_RestoresPasswordWithoutRemovingVerifiedRestriction(string failure)
    {
        using var fixture = new SshHardeningTestFixture();
        ConfigureFailure(fixture, failure);

        await fixture.RunAsync();

        Assert.Contains("/usr/sbin/dropbear -D", fixture.Connections.Commands);
        Assert.Contains("persist-False", fixture.Connections.Commands);
        Assert.NotNull(fixture.Adapter.LastRollbackBackup);
        Assert.Equal(6, fixture.Adapter.LastRollbackBackup!.CommandOutputs.Count);
        Assert.DoesNotContain(fixture.Connections.Commands, command => command.StartsWith("iptables -D INPUT", StringComparison.Ordinal));
        Assert.Contains("verified firewall restriction was retained", fixture.Job.FailureReason);
    }

    [Fact]
    public async Task RollbackFailure_IsReportedWithoutRawOutputAndRetainsRecoveryKey()
    {
        using var fixture = new SshHardeningTestFixture();
        ConfigureFailure(fixture, "firewall");
        var initialFailure = fixture.Connections.FailCommand!;
        fixture.Connections.FailCommand = command => initialFailure(command) ||
            command.StartsWith("iptables -D INPUT", StringComparison.Ordinal);

        await fixture.RunAsync();

        Assert.Equal(SshHardeningStates.Failed, fixture.Job.State);
        Assert.Contains("Rollback was incomplete", fixture.Job.FailureReason);
        Assert.DoesNotContain("raw-device-error", fixture.Job.FailureReason);
        Assert.DoesNotContain(fixture.Connections.Commands, command => command.Contains($"sed -i '\\|^{SshHardeningTestFixture.RecoveryPublicKey}$|d'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_StopsAtCurrentStageAndRunsBestEffortRollback()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Connections.BlockCommand = command => command.Contains("-s 192.0.2.10/32", StringComparison.Ordinal);
        using var cancellation = new CancellationTokenSource();

        var run = fixture.RunAsync(cancellation.Token);
        await fixture.Connections.BlockEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await run;

        Assert.Equal(SshHardeningStates.Canceled, fixture.Job.State);
        Assert.Equal(SshHardeningSteps.RestrictFirewall, fixture.Job.CurrentStep);
        Assert.StartsWith($"Stopped during {SshHardeningSteps.RestrictFirewall}.", fixture.Job.FailureReason);
        Assert.Contains(fixture.Connections.Commands, command => command.StartsWith("iptables -D INPUT", StringComparison.Ordinal));
        Assert.Null(fixture.Execution.Password);
    }

    [Fact]
    public async Task PartialBootstrapKeyInstallation_UsesPasswordOnceForRollback()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Bootstrap.FailCommand = command =>
            command.Contains("printf '%s\\n'", StringComparison.Ordinal) &&
            command.Contains(SshHardeningTestFixture.DevicePublicKey, StringComparison.Ordinal);

        await fixture.RunAsync();

        Assert.Equal(SshHardeningStates.Failed, fixture.Job.State);
        Assert.Equal(SshHardeningSteps.InstallDeviceKey, fixture.Job.CurrentStep);
        Assert.Contains("partially installed device key was removed", fixture.Job.FailureReason);
        Assert.Contains(fixture.Bootstrap.Commands, command =>
            command.StartsWith("if [ -f /etc/dropbear/authorized_keys ]; then sed -i", StringComparison.Ordinal));
        Assert.Equal(0, fixture.Connections.ConnectCount);
        Assert.Null(fixture.Execution.Password);
    }

    [Fact]
    public async Task BackupOutputCap_StopsBeforeInstallingAnyKey()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Bootstrap.Output = command => command switch
        {
            DropbearSshCommands.VerifyRoot => "0\n",
            "cat /etc/passwd" => new string('x', SshHardeningOrchestrator.MaximumCommandOutputCharacters + 1),
            _ => "",
        };

        await fixture.RunAsync();

        Assert.Equal(SshHardeningStates.Failed, fixture.Job.State);
        Assert.Equal(SshHardeningSteps.BackupConfiguration, fixture.Job.CurrentStep);
        Assert.DoesNotContain(fixture.Bootstrap.Commands, command => command.Contains(SshHardeningTestFixture.DevicePublicKey, StringComparison.Ordinal));
        Assert.Equal(0, fixture.Connections.ConnectCount);
    }

    [Fact]
    public async Task HostKeyMismatch_StopsBeforePasswordCommandExecution()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Bootstrap.Observation = new OpenInform.Server.Ssh.SshHostKeyObservation(
            "ssh-rsa",
            OpenInform.Server.Ssh.SshHostKeyFingerprint.FromPublicKey(new byte[32]));

        await fixture.RunAsync();

        Assert.Equal(SshHardeningSteps.VerifyPasswordAccess, fixture.Job.CurrentStep);
        Assert.Empty(fixture.Bootstrap.Commands);
        Assert.Equal(0, fixture.Connections.ConnectCount);
    }

    private static void ConfigureFailure(SshHardeningTestFixture fixture, string failure)
    {
        switch (failure)
        {
            case "password":
                fixture.Bootstrap.FailCommand = command => command == DropbearSshCommands.VerifyRoot;
                break;
            case "backup":
                fixture.Bootstrap.FailCommand = command => command == "cat /etc/passwd";
                break;
            case "install-device":
                fixture.Bootstrap.FailCommand = command => command.Contains(SshHardeningTestFixture.DevicePublicKey, StringComparison.Ordinal);
                break;
            case "verify-device":
                fixture.Connections.FailConnectAt = 1;
                break;
            case "install-recovery":
                fixture.Connections.FailCommand = command => command.Contains(SshHardeningTestFixture.RecoveryPublicKey, StringComparison.Ordinal);
                break;
            case "firewall":
                fixture.Connections.FailCommand = command => command.Contains("-s 192.0.2.10/32", StringComparison.Ordinal);
                break;
            case "verify-restricted":
                fixture.Connections.FailConnectAt = 4;
                break;
            case "disable-password":
                fixture.Connections.FailCommand = command => command.Contains("-s -j -k -D", StringComparison.Ordinal);
                break;
            case "persist":
                fixture.Connections.FailCommand = command => command == "persist-True";
                break;
            case "verify-hardened":
                fixture.Connections.FailConnectAt = 7;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(failure));
        }
    }
}
