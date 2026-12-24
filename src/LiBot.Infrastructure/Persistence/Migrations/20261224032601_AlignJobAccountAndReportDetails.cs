using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AlignJobAccountAndReportDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PATROL_REPORT_ITEM_ENDPOINT_endpoint_id",
                table: "PATROL_REPORT_ITEM");

            migrationBuilder.DropForeignKey(
                name: "FK_PATROL_REPORT_ITEM_PATROL_REPORT_report_id",
                table: "PATROL_REPORT_ITEM");

            migrationBuilder.DropPrimaryKey(
                name: "PK_PATROL_REPORT_ITEM",
                table: "PATROL_REPORT_ITEM");

            migrationBuilder.DropColumn(
                name: "data",
                table: "INVENTORY_REPORT");

            migrationBuilder.RenameTable(
                name: "PATROL_REPORT_ITEM",
                newName: "PATROL_REPORT_DETAIL");

            migrationBuilder.RenameColumn(
                name: "object_key",
                table: "PATROL_REPORT_DETAIL",
                newName: "image_url");

            migrationBuilder.RenameIndex(
                name: "IX_PATROL_REPORT_ITEM_report_id_sequence",
                table: "PATROL_REPORT_DETAIL",
                newName: "IX_PATROL_REPORT_DETAIL_report_id_sequence");

            migrationBuilder.RenameIndex(
                name: "IX_PATROL_REPORT_ITEM_endpoint_id",
                table: "PATROL_REPORT_DETAIL",
                newName: "IX_PATROL_REPORT_DETAIL_endpoint_id");

            migrationBuilder.AddColumn<string>(
                name: "scope_context",
                table: "PATROL_REPORT",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "created_by",
                table: "JOB",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_PATROL_REPORT_DETAIL",
                table: "PATROL_REPORT_DETAIL",
                column: "id");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_created_by",
                table: "JOB",
                column: "created_by");

            migrationBuilder.AddForeignKey(
                name: "FK_JOB_ACCOUNT_created_by",
                table: "JOB",
                column: "created_by",
                principalTable: "ACCOUNT",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_PATROL_REPORT_DETAIL_ENDPOINT_endpoint_id",
                table: "PATROL_REPORT_DETAIL",
                column: "endpoint_id",
                principalTable: "ENDPOINT",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_PATROL_REPORT_DETAIL_PATROL_REPORT_report_id",
                table: "PATROL_REPORT_DETAIL",
                column: "report_id",
                principalTable: "PATROL_REPORT",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_JOB_ACCOUNT_created_by",
                table: "JOB");

            migrationBuilder.DropForeignKey(
                name: "FK_PATROL_REPORT_DETAIL_ENDPOINT_endpoint_id",
                table: "PATROL_REPORT_DETAIL");

            migrationBuilder.DropForeignKey(
                name: "FK_PATROL_REPORT_DETAIL_PATROL_REPORT_report_id",
                table: "PATROL_REPORT_DETAIL");

            migrationBuilder.DropIndex(
                name: "IX_JOB_created_by",
                table: "JOB");

            migrationBuilder.DropPrimaryKey(
                name: "PK_PATROL_REPORT_DETAIL",
                table: "PATROL_REPORT_DETAIL");

            migrationBuilder.DropColumn(
                name: "scope_context",
                table: "PATROL_REPORT");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "JOB");

            migrationBuilder.RenameTable(
                name: "PATROL_REPORT_DETAIL",
                newName: "PATROL_REPORT_ITEM");

            migrationBuilder.RenameColumn(
                name: "image_url",
                table: "PATROL_REPORT_ITEM",
                newName: "object_key");

            migrationBuilder.RenameIndex(
                name: "IX_PATROL_REPORT_DETAIL_report_id_sequence",
                table: "PATROL_REPORT_ITEM",
                newName: "IX_PATROL_REPORT_ITEM_report_id_sequence");

            migrationBuilder.RenameIndex(
                name: "IX_PATROL_REPORT_DETAIL_endpoint_id",
                table: "PATROL_REPORT_ITEM",
                newName: "IX_PATROL_REPORT_ITEM_endpoint_id");

            migrationBuilder.AddColumn<string>(
                name: "data",
                table: "INVENTORY_REPORT",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_PATROL_REPORT_ITEM",
                table: "PATROL_REPORT_ITEM",
                column: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_PATROL_REPORT_ITEM_ENDPOINT_endpoint_id",
                table: "PATROL_REPORT_ITEM",
                column: "endpoint_id",
                principalTable: "ENDPOINT",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_PATROL_REPORT_ITEM_PATROL_REPORT_report_id",
                table: "PATROL_REPORT_ITEM",
                column: "report_id",
                principalTable: "PATROL_REPORT",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
