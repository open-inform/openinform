using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OpenInform.Data.Entities;

namespace OpenInform.Data;

public class OpenInformDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Network> Networks => Set<Network>();
    public DbSet<WifiNetwork> WifiNetworks => Set<WifiNetwork>();
    public DbSet<PortProfile> PortProfiles => Set<PortProfile>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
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
