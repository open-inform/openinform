using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenInform.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class AddPortMirroringMySql : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MirrorPort",
                table: "PortProfiles",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OpMode",
                table: "PortProfiles",
                type: "longtext",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MirrorPort",
                table: "PortProfiles");

            migrationBuilder.DropColumn(
                name: "OpMode",
                table: "PortProfiles");
        }
    }
}
