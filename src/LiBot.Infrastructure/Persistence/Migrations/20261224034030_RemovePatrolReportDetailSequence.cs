using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemovePatrolReportDetailSequence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PATROL_REPORT_DETAIL_report_id_sequence",
                table: "PATROL_REPORT_DETAIL");

            migrationBuilder.DropColumn(
                name: "sequence",
                table: "PATROL_REPORT_DETAIL");

            migrationBuilder.CreateIndex(
                name: "IX_PATROL_REPORT_DETAIL_report_id",
                table: "PATROL_REPORT_DETAIL",
                column: "report_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PATROL_REPORT_DETAIL_report_id",
                table: "PATROL_REPORT_DETAIL");

            migrationBuilder.AddColumn<int>(
                name: "sequence",
                table: "PATROL_REPORT_DETAIL",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_PATROL_REPORT_DETAIL_report_id_sequence",
                table: "PATROL_REPORT_DETAIL",
                columns: new[] { "report_id", "sequence" },
                unique: true);
        }
    }
}
