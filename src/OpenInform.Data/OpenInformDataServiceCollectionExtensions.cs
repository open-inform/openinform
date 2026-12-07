using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace OpenInform.Data;

public static class OpenInformDataServiceCollectionExtensions
{
    // Provider switch: appsettings "Database": { "Provider": "Sqlite"|"MySql",
    // "ConnectionString": "..." }. The concrete context (and its migration
    // set) follows the provider; OpenInformDbContext stays the injection type.
    public static IServiceCollection AddOpenInformData(
        this IServiceCollection services, IConfiguration configuration)
    {
        var provider = configuration["Database:Provider"] ?? "Sqlite";
        var connectionString = configuration.GetConnectionString("OpenInform")
            ?? configuration["Database:ConnectionString"]
            ?? throw new InvalidOperationException(
                "Database:ConnectionString (or ConnectionStrings:OpenInform) is required.");

        if (provider.Equals("MySql", StringComparison.OrdinalIgnoreCase))
        {
            services.AddDbContext<OpenInformMySqlDbContext>(options =>
                options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));
            services.AddScoped<OpenInformDbContext>(sp =>
                sp.GetRequiredService<OpenInformMySqlDbContext>());
        }
        else if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            services.AddDbContext<OpenInformSqliteDbContext>(options =>
                options.UseSqlite(connectionString));
            services.AddScoped<OpenInformDbContext>(sp =>
                sp.GetRequiredService<OpenInformSqliteDbContext>());
        }
        else
        {
            throw new InvalidOperationException(
                $"Unknown Database:Provider '{provider}' (expected 'Sqlite' or 'MySql').");
        }

        return services;
    }
}
