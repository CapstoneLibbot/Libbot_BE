using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210160000_BackfillWorkflowStepNames")]
[DbContext(typeof(LiBotDbContext))]
public sealed class BackfillWorkflowStepNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE dbo.WORKFLOW_STEP
SET name = COALESCE(NULLIF(CASE WHEN ISJSON(configuration) = 1
                               THEN JSON_VALUE(configuration, '$.name') END, N''), name);
""");

    protected override void Down(MigrationBuilder migrationBuilder) { }
}
