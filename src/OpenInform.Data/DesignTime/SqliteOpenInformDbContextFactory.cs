using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OpenInform.Data.DesignTime;

public class SqliteOpenInformDbContextFactory : IDesignTimeDbContextFactory<OpenInformSqliteDbContext>
{
    public OpenInformSqliteDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<OpenInformSqliteDbContext>()
            .UseSqlite("Data Source=openinform-design.db")
            .Options;
        return new OpenInformSqliteDbContext(options);
    }
}
