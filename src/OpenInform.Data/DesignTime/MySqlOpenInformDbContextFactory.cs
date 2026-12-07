using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OpenInform.Data.DesignTime;

// Fixed server version so migrations scaffold offline (AutoDetect would need
// a live server). 10.11 is the oldest MariaDB release the migrations target.
public class MySqlOpenInformDbContextFactory : IDesignTimeDbContextFactory<OpenInformMySqlDbContext>
{
    public OpenInformMySqlDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<OpenInformMySqlDbContext>()
            .UseMySql(
                "Server=localhost;Database=openinform;User=openinform;Password=openinform",
                new MariaDbServerVersion(new Version(10, 11, 18)))
            .Options;
        return new OpenInformMySqlDbContext(options);
    }
}
