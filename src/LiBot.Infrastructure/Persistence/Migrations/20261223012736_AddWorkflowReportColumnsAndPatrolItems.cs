using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkflowReportColumnsAndPatrolItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "captured_count",
                table: "PATROL_REPORT",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "failed_count",
                table: "PATROL_REPORT",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "job_name",
                table: "PATROL_REPORT",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "total_endpoints",
                table: "PATROL_REPORT",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "is_tilted",
                table: "INVENTORY_REPORT_DETAIL",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "review_status",
                table: "INVENTORY_REPORT_DETAIL",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Pending");

            migrationBuilder.CreateTable(
                name: "PATROL_REPORT_ITEM",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    report_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    sequence = table.Column<int>(type: "int", nullable: false),
                    endpoint_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    endpoint_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    failure_reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    object_key = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    captured_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PATROL_REPORT_ITEM", x => x.id);
                    table.ForeignKey(
                        name: "FK_PATROL_REPORT_ITEM_ENDPOINT_endpoint_id",
                        column: x => x.endpoint_id,
                        principalTable: "ENDPOINT",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_PATROL_REPORT_ITEM_PATROL_REPORT_report_id",
                        column: x => x.report_id,
                        principalTable: "PATROL_REPORT",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PATROL_REPORT_ITEM_endpoint_id",
                table: "PATROL_REPORT_ITEM",
                column: "endpoint_id");

            migrationBuilder.CreateIndex(
                name: "IX_PATROL_REPORT_ITEM_report_id_sequence",
                table: "PATROL_REPORT_ITEM",
                columns: new[] { "report_id", "sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PATROL_REPORT_ITEM");

            migrationBuilder.DropColumn(
                name: "captured_count",
                table: "PATROL_REPORT");

            migrationBuilder.DropColumn(
                name: "failed_count",
                table: "PATROL_REPORT");

            migrationBuilder.DropColumn(
                name: "job_name",
                table: "PATROL_REPORT");

            migrationBuilder.DropColumn(
                name: "total_endpoints",
                table: "PATROL_REPORT");

            migrationBuilder.DropColumn(
                name: "is_tilted",
                table: "INVENTORY_REPORT_DETAIL");

            migrationBuilder.DropColumn(
                name: "review_status",
                table: "INVENTORY_REPORT_DETAIL");
        }
    }
}
