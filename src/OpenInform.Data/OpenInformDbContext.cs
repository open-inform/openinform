using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OpenInform.Data.Entities;

namespace OpenInform.Data;

public class OpenInformDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceUplink> DeviceUplinks => Set<DeviceUplink>();
    public DbSet<UplinkEventDelivery> UplinkEventDeliveries => Set<UplinkEventDelivery>();
    public DbSet<UplinkBox> UplinkBoxes => Set<UplinkBox>();
    public DbSet<UplinkBoxKey> UplinkBoxKeys => Set<UplinkBoxKey>();
    public DbSet<Network> Networks => Set<Network>();
    public DbSet<WifiNetwork> WifiNetworks => Set<WifiNetwork>();
    public DbSet<PortProfile> PortProfiles => Set<PortProfile>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<ControllerUser> ControllerUsers => Set<ControllerUser>();
    public DbSet<DeviceSshCredential> DeviceSshCredentials => Set<DeviceSshCredential>();
    public DbSet<SshHardeningJob> SshHardeningJobs => Set<SshHardeningJob>();
    public DbSet<SshSessionAudit> SshSessionAudits => Set<SshSessionAudit>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<FirmwareUpgrade> FirmwareUpgrades => Set<FirmwareUpgrade>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Site>(e =>
        {
            e.Property(s => s.Name).HasMaxLength(128);
            e.Property(s => s.Description).HasMaxLength(1024);
        });

        modelBuilder.Entity<Device>(e =>
        {
            e.HasIndex(d => d.MAC).IsUnique();
            e.Property(d => d.MAC).HasMaxLength(12);
            e.Property(d => d.Model).HasMaxLength(64);
            e.Property(d => d.ModelDisplay).HasMaxLength(128);
            e.Property(d => d.FirmwareVersion).HasMaxLength(64);
            e.Property(d => d.IpAddress).HasMaxLength(45);
            e.Property(d => d.AuthkeyHex).HasMaxLength(32);
            e.Property(d => d.CfgVersion).HasMaxLength(16);
            e.Property(d => d.Name).HasMaxLength(128);
            e.Property(d => d.ProvisionMode).HasMaxLength(32);
            e.HasOne(d => d.Site).WithMany(s => s.Devices)
                .HasForeignKey(d => d.SiteId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UplinkBox>(e =>
        {
            e.Property(b => b.Name).HasMaxLength(128);
            e.Property(b => b.EventUrl).HasMaxLength(2048);
        });

        modelBuilder.Entity<UplinkBoxKey>(e =>
        {
            e.HasIndex(k => new { k.BoxId, k.KeyId }).IsUnique();
            e.Property(k => k.KeyId).HasMaxLength(64);
            e.Property(k => k.ProtectedSecret).HasMaxLength(2048);
            e.Property(k => k.State).HasMaxLength(16);
            e.HasOne(k => k.Box).WithMany(b => b.Keys)
                .HasForeignKey(k => k.BoxId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeviceUplink>(e =>
        {
            e.HasIndex(u => u.DeviceId).IsUnique();
            e.HasIndex(u => new { u.BoxId, u.InterfaceName }).IsUnique();
            e.Property(u => u.InterfaceName).HasMaxLength(15);
            e.Property(u => u.DesiredMode).HasMaxLength(32);
            e.Property(u => u.AcknowledgedMode).HasMaxLength(32);
            e.Property(u => u.FailoverTunnelAddress).HasMaxLength(45);
            e.Property(u => u.FailoverTunnelNetmask).HasMaxLength(45);
            e.Property(u => u.InformUrl).HasMaxLength(512);
            e.Property(u => u.RecoveryInformUrl).HasMaxLength(512);
            e.Property(u => u.PendingInformUrl).HasMaxLength(512);
            e.Property(u => u.LeaseAddress).HasMaxLength(45);
            e.Property(u => u.LeaseGateway).HasMaxLength(45);
            e.Property(u => u.LeaseEvent).HasMaxLength(16);
            e.Property(u => u.LastEventBodySha256).HasMaxLength(64);
            e.Property(u => u.RollbackReason).HasMaxLength(32);
            e.Property(u => u.RollbackState).HasMaxLength(32);
            e.Property(u => u.RollbackLastError).HasMaxLength(1024);
            e.Property(u => u.Apn).HasMaxLength(128);
            e.Property(u => u.Iccid).HasMaxLength(22);
            e.Property(u => u.AuthType).HasMaxLength(32);
            e.Property(u => u.PdpType).HasMaxLength(16);
            e.Property(u => u.Username).HasMaxLength(256);
            e.Property(u => u.Password).HasMaxLength(256);
            e.HasOne(u => u.Device).WithOne()
                .HasForeignKey<DeviceUplink>(u => u.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(u => u.Box).WithMany()
                .HasForeignKey(u => u.BoxId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UplinkEventDelivery>(e =>
        {
            e.HasKey(d => new { d.BoxId, d.DeliveryId });
            e.Property(d => d.KeyId).HasMaxLength(64);
            e.Property(d => d.DeliveryId).HasMaxLength(128);
            e.Property(d => d.InterfaceName).HasMaxLength(15);
            e.Property(d => d.BodySha256).HasMaxLength(64);
            e.HasOne(d => d.Box).WithMany()
                .HasForeignKey(d => d.BoxId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Network>(e =>
        {
            e.Property(n => n.Name).HasMaxLength(128);
            e.Property(n => n.Subnet).HasMaxLength(64);
            e.Property(n => n.Purpose).HasMaxLength(64);
            e.HasOne(n => n.Site).WithMany(s => s.Networks)
                .HasForeignKey(n => n.SiteId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WifiNetwork>(e =>
        {
            e.Property(w => w.Ssid).HasMaxLength(32);
            e.Property(w => w.Passphrase).HasMaxLength(64);
            e.Property(w => w.Bands).HasMaxLength(32);
            e.HasOne(w => w.Site).WithMany(s => s.WifiNetworks)
                .HasForeignKey(w => w.SiteId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PortProfile>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(128);
            e.Property(p => p.PoeMode).HasMaxLength(16);
            e.HasOne(p => p.Site).WithMany(s => s.PortProfiles)
                .HasForeignKey(p => p.SiteId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminUser>(e =>
        {
            e.HasIndex(u => u.Username).IsUnique();
            e.Property(u => u.Username).HasMaxLength(64);
            e.Property(u => u.PasswordHashBc).HasMaxLength(128);
            e.Property(u => u.PasswordHashCrypt).HasMaxLength(128);
        });

        modelBuilder.Entity<ControllerUser>(e =>
        {
            e.HasIndex(u => u.Username).IsUnique();
            e.Property(u => u.Username).HasMaxLength(64);
            e.Property(u => u.PasswordHash).HasMaxLength(256);
            e.Property(u => u.Role).HasMaxLength(32);
            e.Property(u => u.ProtectedTotpSecret).HasMaxLength(2048);
        });

        modelBuilder.Entity<DeviceSshCredential>(e =>
        {
            e.HasIndex(c => c.DeviceId).IsUnique();
            e.Property(c => c.Username).HasMaxLength(64);
            e.Property(c => c.PublicKey).HasMaxLength(4096);
            e.Property(c => c.HostKeyAlgorithm).HasMaxLength(64);
            e.Property(c => c.HostKeySha256Fingerprint).HasMaxLength(64);
            e.HasOne(c => c.Device).WithOne()
                .HasForeignKey<DeviceSshCredential>(c => c.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SshHardeningJob>(e =>
        {
            e.HasIndex(j => j.State);
            e.Property(j => j.State).HasMaxLength(32);
            e.Property(j => j.CurrentStep).HasMaxLength(64);
            e.Property(j => j.FailureReason).HasMaxLength(1024);
            e.Property(j => j.RecoveryPublicKey).HasMaxLength(4096);
            e.Property(j => j.Attempt).HasDefaultValue(1);
            e.HasOne(j => j.Device).WithMany()
                .HasForeignKey(j => j.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(j => j.RequestedByUser).WithMany()
                .HasForeignKey(j => j.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SshSessionAudit>(e =>
        {
            e.HasIndex(a => a.StartedAt);
            e.Property(a => a.Username).HasMaxLength(64);
            e.Property(a => a.DeviceIdentity).HasMaxLength(128);
            e.Property(a => a.DeviceMAC).HasMaxLength(12);
            e.Property(a => a.Outcome).HasMaxLength(32);
            e.Property(a => a.FailureReason).HasMaxLength(1024);
            e.Property(a => a.SourceAddress).HasMaxLength(45);
            e.Property(a => a.HostKeySha256Fingerprint).HasMaxLength(64);
            e.Property(a => a.Reason).HasMaxLength(512);
            e.HasOne(a => a.User).WithMany()
                .HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(a => a.Device).WithMany()
                .HasForeignKey(a => a.DeviceId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Setting>(e =>
        {
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasMaxLength(128);
            e.Property(s => s.Value).HasMaxLength(256);
        });

        modelBuilder.Entity<FirmwareUpgrade>(e =>
        {
            e.Property(u => u.TargetVersion).HasMaxLength(64);
            e.Property(u => u.RawModel).HasMaxLength(64);
            e.Property(u => u.FileName).HasMaxLength(256);
            e.Property(u => u.FailureReason).HasMaxLength(256);
            e.HasOne(u => u.Device).WithMany()
                .HasForeignKey(u => u.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        // All datetimes are UTC; normalize kind on write and read.
        var utc = new ValueConverter<DateTime, DateTime>(
            v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
            v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType == typeof(DateTime) || property.ClrType == typeof(DateTime?))
                    property.SetValueConverter(utc);
            }
    }
}
