using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;

namespace OpenInform.Server.Tests;

public sealed class SshManagementPersistenceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly OpenInformSqliteDbContext _db;

    public SshManagementPersistenceTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<OpenInformSqliteDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new OpenInformSqliteDbContext(options);
        _db.Database.Migrate();
    }

    [Fact]
    public async Task ControllerUsers_RequireUniqueUsernames_AndLeaveLegacyAdminsSeparate()
    {
        _db.ControllerUsers.Add(NewUser("security-admin"));
        _db.AdminUsers.Add(new AdminUser
        {
            Username = "security-admin",
            PasswordHashBc = "legacy-bcrypt-hash",
            PasswordHashCrypt = "legacy-device-crypt-hash",
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();

        _db.ControllerUsers.Add(NewUser("security-admin"));
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());

        Assert.Equal(1, await _db.ControllerUsers.CountAsync());
        Assert.Equal(1, await _db.AdminUsers.CountAsync());
    }

    [Fact]
    public async Task DeviceSshCredentials_AllowOnlyOnePerDevice()
    {
        var device = NewDevice();
        _db.Devices.Add(device);
        _db.DeviceSshCredentials.Add(NewCredential(device));
        await _db.SaveChangesAsync();

        _db.ChangeTracker.Clear();
        var duplicate = NewCredential(device);
        duplicate.Device = null;
        duplicate.DeviceId = device.Id;
        _db.DeviceSshCredentials.Add(duplicate);
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());

        Assert.Equal(1, await _db.DeviceSshCredentials.CountAsync());
    }

    [Fact]
    public async Task HardeningJobs_PersistWorkflowAndRecoveryMetadata()
    {
        var user = NewUser("security-admin");
        var device = NewDevice();
        var createdAt = DateTime.UtcNow;
        _db.ControllerUsers.Add(user);
        _db.Devices.Add(device);
        _db.SshHardeningJobs.Add(new SshHardeningJob
        {
            Device = device,
            RequestedByUser = user,
            State = "Verifying",
            CurrentStep = "VerifyRecoveryKey",
            FailureReason = "Previous attempt failed safely",
            RecoveryPublicKey = "ssh-ed25519 test-recovery-public-key",
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
        });
        await _db.SaveChangesAsync();

        var job = await _db.SshHardeningJobs.AsNoTracking().SingleAsync();
        Assert.Equal(1, job.Attempt);
        Assert.Equal(device.Id, job.DeviceId);
        Assert.Equal(user.Id, job.RequestedByUserId);
        Assert.Equal("Verifying", job.State);
        Assert.Equal("VerifyRecoveryKey", job.CurrentStep);
        Assert.Equal("ssh-ed25519 test-recovery-public-key", job.RecoveryPublicKey);
    }

    [Fact]
    public async Task SessionAudits_RetainMetadataWhenUserAndDeviceAreDeleted()
    {
        var user = NewUser("security-admin");
        var device = NewDevice();
        _db.ControllerUsers.Add(user);
        _db.Devices.Add(device);
        _db.SshSessionAudits.Add(new SshSessionAudit
        {
            User = user,
            Username = user.Username,
            Device = device,
            DeviceIdentity = "Test modem",
            DeviceMAC = device.MAC,
            StartedAt = DateTime.UtcNow,
            Outcome = "Closed",
            SourceAddress = "192.0.2.10",
            HostKeySha256Fingerprint = "SHA256:test-fingerprint",
            Reason = "Persistence validation",
        });
        await _db.SaveChangesAsync();

        _db.ControllerUsers.Remove(user);
        _db.Devices.Remove(device);
        await _db.SaveChangesAsync();

        var audit = await _db.SshSessionAudits.AsNoTracking().SingleAsync();
        Assert.Null(audit.UserId);
        Assert.Null(audit.DeviceId);
        Assert.Equal("security-admin", audit.Username);
        Assert.Equal("Test modem", audit.DeviceIdentity);
        Assert.Equal("020000000001", audit.DeviceMAC);
        Assert.Equal("Closed", audit.Outcome);
        Assert.Equal("SHA256:test-fingerprint", audit.HostKeySha256Fingerprint);
    }

    [Fact]
    public void Model_ContainsOnlyProtectedSecretFields_AndNoTerminalContent()
    {
        var controllerUserProperties = PropertyNames<ControllerUser>();
        Assert.Contains("ProtectedTotpSecret", controllerUserProperties);
        Assert.DoesNotContain("TotpSecret", controllerUserProperties);

        var credentialProperties = PropertyNames<DeviceSshCredential>();
        Assert.Contains("ProtectedPrivateKey", credentialProperties);
        Assert.DoesNotContain("PrivateKey", credentialProperties);

        var auditProperties = PropertyNames<SshSessionAudit>();
        Assert.DoesNotContain(auditProperties, name =>
            name.Contains("Terminal", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Recording", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Content", StringComparison.OrdinalIgnoreCase));
    }

    private HashSet<string> PropertyNames<TEntity>() where TEntity : class =>
        _db.Model.FindEntityType(typeof(TEntity))!.GetProperties().Select(p => p.Name).ToHashSet();

    private static ControllerUser NewUser(string username) => new()
    {
        Username = username,
        PasswordHash = "test-password-hash",
        Role = ControllerUserRoles.SecurityAdmin,
        ProtectedTotpSecret = "protected-test-totp-secret",
        TotpEnabled = true,
        LastUsedTotpStep = 12345,
        CreatedAt = DateTime.UtcNow,
    };

    private static Device NewDevice() => new()
    {
        MAC = "020000000001",
        Model = "TestModel",
        State = DeviceState.Adopted,
        Site = new Site { Name = "Persistence test site" },
    };

    private static DeviceSshCredential NewCredential(Device device) => new()
    {
        Device = device,
        Username = "admin",
        ProtectedPrivateKey = "protected-test-private-key",
        PublicKey = "ssh-ed25519 test-device-public-key",
        HostKeyAlgorithm = "ssh-ed25519",
        HostKeySha256Fingerprint = "SHA256:test-fingerprint",
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
