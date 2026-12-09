using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using OpenInform.Data;

namespace OpenInform.Server.Tests;

public class SshMigrationContractTests
{
    public static TheoryData<Type, Type, string> ProviderMigrations => new()
    {
        {
            typeof(OpenInformSqliteDbContext),
            typeof(Data.Migrations.Sqlite.AddSshManagementPersistence),
            "20261209021446_AddSshManagementPersistence"
        },
        {
            typeof(OpenInformMySqlDbContext),
            typeof(Data.Migrations.MySql.AddSshManagementPersistence),
            "20261209021448_AddSshManagementPersistence"
        },
    };

    [Theory]
    [MemberData(nameof(ProviderMigrations))]
    public void SshMigration_TargetsItsProviderAndCreatesRequiredTables(
        Type contextType, Type migrationType, string migrationId)
    {
        var context = Assert.Single(migrationType.GetCustomAttributes(typeof(DbContextAttribute), false));
        var migrationAttribute = Assert.Single(
            migrationType.GetCustomAttributes(typeof(MigrationAttribute), false));
        var migration = Assert.IsAssignableFrom<Migration>(Activator.CreateInstance(migrationType));

        Assert.Equal(contextType, ((DbContextAttribute)context).ContextType);
        Assert.Equal(migrationId, ((MigrationAttribute)migrationAttribute).Id);

        var operations = migration.UpOperations;
        var tables = operations.OfType<CreateTableOperation>().ToDictionary(operation => operation.Name);
        Assert.Equal(
            ["ControllerUsers", "DeviceSshCredentials", "SshHardeningJobs", "SshSessionAudits"],
            tables.Keys.Order().ToArray());

        var indexes = operations.OfType<CreateIndexOperation>().ToArray();
        Assert.Contains(indexes, operation =>
            operation.Table == "ControllerUsers" &&
            operation.Columns.SequenceEqual(["Username"]) && operation.IsUnique);
        Assert.Contains(indexes, operation =>
            operation.Table == "DeviceSshCredentials" &&
            operation.Columns.SequenceEqual(["DeviceId"]) && operation.IsUnique);
    }
}
