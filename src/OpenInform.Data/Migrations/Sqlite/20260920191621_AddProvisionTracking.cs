using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenInform.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddProvisionTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastPushedSystemCfg",
                table: "Devices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PortOverridesJson",
                table: "Devices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ProvisionAckPending",
                table: "Devices",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ProvisionMode",
                table: "Devices",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "ProvisionPending",
                table: "Devices",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "PasswordHashCrypt",
                table: "AdminUsers",
                type: "TEXT",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastPushedSystemCfg",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "PortOverridesJson",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "ProvisionAckPending",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "ProvisionMode",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "ProvisionPending",
                table: "Devices");

            migrationBuilder.DropColumn(
                name: "PasswordHashCrypt",
                table: "AdminUsers");
        }
    }
}
