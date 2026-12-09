using OpenInform.Data.Entities;
using OpenInform.Server.Services.SshHardening;

namespace OpenInform.Server.Tests;

public sealed class SshHardeningValidationTests
{
    [Fact]
    public void PublicKeyValidation_NormalizesAwayCommentAndRejectsNonCanonicalInput()
    {
        var normalized = SshHardeningInput.NormalizePublicKey(
            $"{SshHardeningTestFixture.RecoveryPublicKey} offline-recovery",
            "recoveryPublicKey");

        Assert.Equal(SshHardeningTestFixture.RecoveryPublicKey, normalized);
        Assert.Throws<SshHardeningRequestException>(() => SshHardeningInput.NormalizePublicKey(
            $"ssh-rsa {SshHardeningTestFixture.RecoveryPublicKey.Split(' ')[1]}", "recoveryPublicKey"));
        Assert.Throws<SshHardeningRequestException>(() => SshHardeningInput.NormalizePublicKey(
            $" {SshHardeningTestFixture.RecoveryPublicKey}", "recoveryPublicKey"));
        Assert.Throws<SshHardeningRequestException>(() => SshHardeningInput.NormalizePublicKey(
            "ssh-ed25519 AAAA", "recoveryPublicKey"));
    }

    [Theory]
    [InlineData("192.0.2.10/32", "192.0.2.10/32")]
    [InlineData("192.0.2.0/24", "192.0.2.0/24")]
    [InlineData("2001:db8::1/128", "2001:db8::1/128")]
    [InlineData("2001:db8::/64", "2001:db8::/64")]
    public void ControllerCidr_AcceptsOnlyCanonicalNetworks(string input, string expected)
    {
        Assert.Equal(expected, SshHardeningInput.NormalizeControllerCidr(input));
    }

    [Theory]
    [InlineData("192.0.2.1/24")]
    [InlineData("192.0.2.1/0")]
    [InlineData("127.0.0.1/32")]
    [InlineData("224.0.0.1/32")]
    [InlineData("2001:db8::1/64")]
    [InlineData("::1/128")]
    [InlineData("192.0.2.1")]
    [InlineData("192.0.2.1/32; reboot")]
    public void ControllerCidr_RejectsHostBitsUnsafeNetworksAndShellText(string input)
    {
        Assert.Throws<SshHardeningRequestException>(() => SshHardeningInput.NormalizeControllerCidr(input));
    }

    [Fact]
    public async Task CandidateU5GProfile_IsDiscoverableButCannotExecute()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Device.Model = DropbearSshProfileResolver.CandidateModel;
        fixture.Device.FirmwareVersion = DropbearSshProfileResolver.CandidateFirmware;
        fixture.Db.SaveChanges();
        var resolver = new DropbearSshProfileResolver();
        var orchestrator = fixture.CreateOrchestrator(resolver);

        var plan = await orchestrator.GetPlanAsync(fixture.Device.MAC, "192.0.2.10/32", CancellationToken.None);
        Assert.False(plan.HardwareValidated);
        Assert.False(plan.PersistenceValidated);

        var exception = await Assert.ThrowsAsync<SshHardeningRequestException>(() =>
            orchestrator.ValidateStartAsync(fixture.Device.MAC, fixture.NewStartRequest(), CancellationToken.None));
        Assert.Equal(422, exception.StatusCode);
        Assert.Contains("hardware validation", exception.Message);
        Assert.Empty(fixture.Bootstrap.Commands);
        Assert.Equal(0, fixture.Connections.ConnectCount);
    }

    [Fact]
    public async Task UnknownFirmware_FailsClosedBeforeAnyConnection()
    {
        using var fixture = new SshHardeningTestFixture();
        fixture.Device.FirmwareVersion = "different";

        await Assert.ThrowsAsync<SshHardeningRequestException>(() =>
            fixture.Orchestrator.ValidateStartAsync(fixture.Device.MAC, fixture.NewStartRequest(), CancellationToken.None));

        Assert.Empty(fixture.Bootstrap.Commands);
        Assert.Equal(0, fixture.Connections.ConnectCount);
    }

    [Fact]
    public async Task StartValidation_RejectsRecoveryKeyThatDuplicatesDeviceKey()
    {
        using var fixture = new SshHardeningTestFixture();
        var request = fixture.NewStartRequest();
        request.RecoveryPublicKey = SshHardeningTestFixture.DevicePublicKey;

        var exception = await Assert.ThrowsAsync<SshHardeningRequestException>(() =>
            fixture.Orchestrator.ValidateStartAsync(fixture.Device.MAC, request, CancellationToken.None));

        Assert.Equal(400, exception.StatusCode);
        Assert.Empty(fixture.Bootstrap.Commands);
    }

    [Fact]
    public void PublicKeyCommands_UseValidatedDropbearPathAndPreserveExistingDirectoryMode()
    {
        var install = DropbearSshCommands.InstallPublicKey(SshHardeningTestFixture.DevicePublicKey);
        var remove = DropbearSshCommands.RemovePublicKey(SshHardeningTestFixture.DevicePublicKey);

        Assert.StartsWith("if [ ! -d /etc/dropbear ]; then", install, StringComparison.Ordinal);
        Assert.Contains("chmod 700 /etc/dropbear; fi", install, StringComparison.Ordinal);
        Assert.Contains(DropbearSshCommands.AuthorizedKeysPath, install, StringComparison.Ordinal);
        Assert.Contains(DropbearSshCommands.AuthorizedKeysPath, remove, StringComparison.Ordinal);
        Assert.Contains(
            $"if [ -f {DropbearSshCommands.AuthorizedKeysPath} ]; then cat {DropbearSshCommands.AuthorizedKeysPath}; fi",
            DropbearSshCommands.BackupCommands);
        Assert.DoesNotContain("/root/.ssh", install, StringComparison.Ordinal);
        Assert.DoesNotContain("/root/.ssh", remove, StringComparison.Ordinal);
    }

    [Fact]
    public void FirewallCommands_CoverBothFamiliesAndPreserveEstablishedSsh()
    {
        var commands = DropbearSshCommands.RestrictFirewall("192.0.2.10/32");

        Assert.Equal(9, commands.Count);
        Assert.Contains("iptables -A OPENINFORM_SSH -p tcp --dport 22 -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT", commands);
        Assert.Contains("ip6tables -A OPENINFORM_SSH -p tcp --dport 22 -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT", commands);
        Assert.Single(commands, command => command.Contains("-s 192.0.2.10/32", StringComparison.Ordinal));
        Assert.Equal(2, commands.Count(command => command.EndsWith("-j DROP", StringComparison.Ordinal)));
    }

    [Fact]
    public void CommandBuilders_RevalidateInputsInsteadOfInterpolatingCallerText()
    {
        Assert.Throws<SshHardeningRequestException>(() => DropbearSshCommands.InstallPublicKey(
            "ssh-ed25519 AAAA'; reboot; '"));
        Assert.Throws<SshHardeningRequestException>(() => DropbearSshCommands.RemovePublicKey(
            "ssh-ed25519 AAAA'; reboot; '"));
        Assert.Throws<SshHardeningRequestException>(() => DropbearSshCommands.RestrictFirewall(
            "192.0.2.10/32; reboot"));
        Assert.Throws<ArgumentException>(() => DropbearSshCommands.CheckFirewallAbsent("iptables; reboot"));
    }

    [Fact]
    public void PendingAdapter_DefinesSystemCfgIntentWithoutInventingPersistenceCommands()
    {
        var adapter = new DropbearSystemCfgAdapter();

        Assert.False(adapter.PersistenceValidated);
        Assert.Equal("disabled", adapter.IntendedSettings(hardened: true)["sshd.auth.passwd"]);
        Assert.Throws<InvalidOperationException>(() => adapter.BuildPersistenceCommands(hardened: true));
        Assert.Throws<InvalidOperationException>(() => adapter.BuildDaemonCommands(hardened: true));
        Assert.Throws<InvalidOperationException>(() => adapter.BuildRollbackCommands(
            new DropbearSshBackup(new Dictionary<string, string>())));
    }

    [Fact]
    public async Task ProvisioningPolicy_PreservesActiveCompletedAndPartiallyRestrictedDevices()
    {
        using var fixture = new SshHardeningTestFixture();
        var policy = new SshProvisioningPolicy(fixture.Db);

        Assert.True((await policy.EvaluateAsync(fixture.Device.Id)).PreserveHardenedSsh);

        fixture.Job.State = SshHardeningStates.Failed;
        fixture.Job.CurrentStep = SshHardeningSteps.BackupConfiguration;
        await fixture.Db.SaveChangesAsync();
        Assert.False((await policy.EvaluateAsync(fixture.Device.Id)).PreserveHardenedSsh);

        fixture.Job.CurrentStep = SshHardeningSteps.DisablePasswordAndForwarding;
        await fixture.Db.SaveChangesAsync();
        Assert.True((await policy.EvaluateAsync(fixture.Device.Id)).PreserveHardenedSsh);

        fixture.Job.State = SshHardeningStates.Succeeded;
        fixture.Job.CurrentStep = SshHardeningSteps.VerifyHardenedAccess;
        await fixture.Db.SaveChangesAsync();
        Assert.True((await policy.EvaluateAsync(fixture.Device.Id)).PreserveHardenedSsh);
    }
}
