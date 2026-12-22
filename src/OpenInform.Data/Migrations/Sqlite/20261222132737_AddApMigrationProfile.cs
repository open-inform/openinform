using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenInform.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddApMigrationProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProtectedApMigrationProfile",
                table: "Devices",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProtectedApMigrationProfile",
                table: "Devices");
        }
    }
}
