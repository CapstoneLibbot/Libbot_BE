using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveShelfAnchorMapId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SHELF_ANCHOR_MAP_map_id",
                table: "SHELF_ANCHOR");

            migrationBuilder.DropIndex(
                name: "IX_SHELF_ANCHOR_map_id",
                table: "SHELF_ANCHOR");

            migrationBuilder.DropIndex(
                name: "IX_SHELF_ANCHOR_shelf_id_map_id",
                table: "SHELF_ANCHOR");

            migrationBuilder.DropColumn(
                name: "map_id",
                table: "SHELF_ANCHOR");

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_ANCHOR_shelf_id",
                table: "SHELF_ANCHOR",
                column: "shelf_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SHELF_ANCHOR_shelf_id",
                table: "SHELF_ANCHOR");

            migrationBuilder.AddColumn<Guid>(
                name: "map_id",
                table: "SHELF_ANCHOR",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_ANCHOR_map_id",
                table: "SHELF_ANCHOR",
                column: "map_id");

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_ANCHOR_shelf_id_map_id",
                table: "SHELF_ANCHOR",
                columns: new[] { "shelf_id", "map_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SHELF_ANCHOR_MAP_map_id",
                table: "SHELF_ANCHOR",
                column: "map_id",
                principalTable: "MAP",
                principalColumn: "id");
        }
    }
}
