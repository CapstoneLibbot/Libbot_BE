using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261211100000_AddPendingInventoryCompletion")]
[DbContext(typeof(LiBotDbContext))]
public sealed class AddPendingInventoryCompletion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name: "pending_inventory_completion", table: "JOB", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "pending_inventory_completion", table: "JOB");
}
