using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenInform.Data.Migrations.MySql
{
    /// <inheritdoc />
    public partial class AddUplinkEventV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_UplinkEventDeliveries",
                table: "UplinkEventDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_DeviceUplinks_InterfaceName",
                table: "DeviceUplinks");

            migrationBuilder.AddColumn<Guid>(
                name: "BoxId",
                table: "UplinkEventDeliveries",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "KeyId",
                table: "UplinkEventDeliveries",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "BoxId",
                table: "DeviceUplinks",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "LastEventBodySha256",
                table: "DeviceUplinks",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "RollbackAcknowledgedAt",
                table: "DeviceUplinks",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RollbackAwaitingPriorAck",
                table: "DeviceUplinks",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "RollbackGeneration",
                table: "DeviceUplinks",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RollbackLastError",
                table: "DeviceUplinks",
                type: "varchar(1024)",
                maxLength: 1024,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RollbackReason",
                table: "DeviceUplinks",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "RollbackRequestedAt",
                table: "DeviceUplinks",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RollbackRequired",
                table: "DeviceUplinks",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "RollbackState",
                table: "DeviceUplinks",
                type: "varchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddPrimaryKey(
                name: "PK_UplinkEventDeliveries",
                table: "UplinkEventDeliveries",
                columns: new[] { "BoxId", "DeliveryId" });

            migrationBuilder.CreateTable(
                name: "UplinkBoxes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EventUrl = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DisabledAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UplinkBoxes", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "UplinkBoxes",
                columns: new[] { "Id", "Name", "EventUrl", "CreatedAt", "DisabledAt" },
                values: new object[]
                {
                    new Guid("00000000-0000-0000-0000-000000000000"),
                    "Legacy v1 (re-enrollment required)",
                    "https://invalid.local/api/uplink-events",
                    new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc)
                });

            migrationBuilder.CreateTable(
                name: "UplinkBoxKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    BoxId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    KeyId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProtectedSecret = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    State = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    LastUsedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    RevokedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UplinkBoxKeys", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UplinkBoxKeys_UplinkBoxes_BoxId",
                        column: x => x.BoxId,
                        principalTable: "UplinkBoxes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceUplinks_BoxId_InterfaceName",
                table: "DeviceUplinks",
                columns: new[] { "BoxId", "InterfaceName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UplinkBoxKeys_BoxId_KeyId",
                table: "UplinkBoxKeys",
                columns: new[] { "BoxId", "KeyId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_DeviceUplinks_UplinkBoxes_BoxId",
                table: "DeviceUplinks",
                column: "BoxId",
                principalTable: "UplinkBoxes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_UplinkEventDeliveries_UplinkBoxes_BoxId",
                table: "UplinkEventDeliveries",
                column: "BoxId",
                principalTable: "UplinkBoxes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DeviceUplinks_UplinkBoxes_BoxId",
                table: "DeviceUplinks");

            migrationBuilder.DropForeignKey(
                name: "FK_UplinkEventDeliveries_UplinkBoxes_BoxId",
                table: "UplinkEventDeliveries");

            migrationBuilder.DropTable(
                name: "UplinkBoxKeys");

            migrationBuilder.DropTable(
                name: "UplinkBoxes");

            migrationBuilder.DropPrimaryKey(
                name: "PK_UplinkEventDeliveries",
                table: "UplinkEventDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_DeviceUplinks_BoxId_InterfaceName",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "BoxId",
                table: "UplinkEventDeliveries");

            migrationBuilder.DropColumn(
                name: "KeyId",
                table: "UplinkEventDeliveries");

            migrationBuilder.DropColumn(
                name: "BoxId",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "LastEventBodySha256",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackAcknowledgedAt",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackAwaitingPriorAck",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackGeneration",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackLastError",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackReason",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackRequestedAt",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackRequired",
                table: "DeviceUplinks");

            migrationBuilder.DropColumn(
                name: "RollbackState",
                table: "DeviceUplinks");

            migrationBuilder.AddPrimaryKey(
                name: "PK_UplinkEventDeliveries",
                table: "UplinkEventDeliveries",
                column: "DeliveryId");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceUplinks_InterfaceName",
                table: "DeviceUplinks",
                column: "InterfaceName",
                unique: true);
        }
    }
}
