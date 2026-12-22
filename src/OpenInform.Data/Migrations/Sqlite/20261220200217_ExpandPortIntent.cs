using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenInform.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class ExpandPortIntent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Autoneg",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Duplex",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Enabled",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExcludedVlanIds",
                table: "PortProfiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "Isolation",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Keepalive",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LldpMedEnabled",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LldpMedTopologyNotify",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "OmitVlanMembership",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PortSecurity",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SpeedMbps",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "StpPortMode",
                table: "PortProfiles",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Autoneg",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "Duplex",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "Enabled",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "ExcludedVlanIds",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "Isolation",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "Keepalive",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "LldpMedEnabled",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "LldpMedTopologyNotify",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "OmitVlanMembership",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "PortSecurity",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "SpeedMbps",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "StpPortMode",
                table: "PortProfiles");
        }
    }
}
