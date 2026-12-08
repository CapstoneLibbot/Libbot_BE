using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261208201500_ReplaceLockedAccountStatus")]
[DbContext(typeof(LiBotDbContext))]
public sealed class ReplaceLockedAccountStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
UPDATE dbo.[ACCOUNT]
SET [Status] = N'Inactive'
WHERE UPPER(LTRIM(RTRIM([Status]))) = N'LOCKED';
""");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
