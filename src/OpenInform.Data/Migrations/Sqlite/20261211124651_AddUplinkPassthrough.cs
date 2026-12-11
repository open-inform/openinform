using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenInform.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddUplinkPassthrough : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeviceUplinks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    InterfaceName = table.Column<string>(type: "TEXT", maxLength: 15, nullable: false),
                    DesiredMode = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    AcknowledgedMode = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    FailoverTunnelAddress = table.Column<string>(type: "TEXT", maxLength: 45, nullable: false),
                    FailoverTunnelNetmask = table.Column<string>(type: "TEXT", maxLength: 45, nullable: false),
                    InformUrl = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    RecoveryInformUrl = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    PendingInformUrl = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    LastGeneration = table.Column<long>(type: "INTEGER", nullable: false),
                    LeaseAddress = table.Column<string>(type: "TEXT", maxLength: 45, nullable: true),
                    LeasePrefixLength = table.Column<int>(type: "INTEGER", nullable: true),
                    LeaseGateway = table.Column<string>(type: "TEXT", maxLength: 45, nullable: true),
                    LeaseEvent = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    Apn = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Iccid = table.Column<string>(type: "TEXT", maxLength: 22, nullable: true),
                    AuthType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    PdpType = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Username = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Password = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Roaming = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceUplinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DeviceUplinks_Devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UplinkEventDeliveries",
                columns: table => new
                {
                    DeliveryId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    InterfaceName = table.Column<string>(type: "TEXT", maxLength: 15, nullable: false),
                    BodySha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Generation = table.Column<long>(type: "INTEGER", nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UplinkEventDeliveries", x => x.DeliveryId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceUplinks_DeviceId",
                table: "DeviceUplinks",
                column: "DeviceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeviceUplinks_InterfaceName",
                table: "DeviceUplinks",
                column: "InterfaceName",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeviceUplinks");

            migrationBuilder.DropTable(
                name: "UplinkEventDeliveries");
        }
    }
}
