using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMobileDevice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MOBILE_DEVICE",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    robot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    device_name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    secret_hash = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    pairing_code_hash = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    pairing_expires_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    paired_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    revoked_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MOBILE_DEVICE", x => x.id);
                    table.ForeignKey(
                        name: "FK_MOBILE_DEVICE_ROBOT_robot_id",
                        column: x => x.robot_id,
                        principalTable: "ROBOT",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MOBILE_DEVICE_robot_id",
                table: "MOBILE_DEVICE",
                column: "robot_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MOBILE_DEVICE");
        }
    }
}
