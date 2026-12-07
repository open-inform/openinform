using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenInform.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddReleasePending : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ReleasePendingAt",
                table: "Devices",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReleasePendingAt",
                table: "Devices");
        }
    }
}
