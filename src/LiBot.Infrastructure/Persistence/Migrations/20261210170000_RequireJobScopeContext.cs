using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210170000_RequireJobScopeContext")]
[DbContext(typeof(LiBotDbContext))]
public sealed class RequireJobScopeContext : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("UPDATE dbo.JOB SET scope_context = N'{}' WHERE scope_context IS NULL OR LTRIM(RTRIM(scope_context)) = N'';");
        migrationBuilder.AlterColumn<string>(name: "scope_context", table: "JOB", nullable: false,
            oldClrType: typeof(string), oldNullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<string>(name: "scope_context", table: "JOB", nullable: true,
            oldClrType: typeof(string));
}
