using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261223160000_RenameFacilityGuidanceWorkflow")]
[DbContext(typeof(LiBotDbContext))]
public sealed class RenameFacilityGuidanceWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE dbo.WORKFLOW
SET name = N'Tìm và hướng dẫn đến khu vực'
WHERE code = N'SEARCH_AND_GUIDE_TO_FACILITY';
""");

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE dbo.WORKFLOW
SET name = N'Tìm và hướng dẫn đến facility'
WHERE code = N'SEARCH_AND_GUIDE_TO_FACILITY';
""");
}
