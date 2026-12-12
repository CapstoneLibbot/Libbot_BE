using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210140000_NormalizeDirectJobStepOrder")]
[DbContext(typeof(LiBotDbContext))]
public sealed class NormalizeDirectJobStepOrder : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE js SET sequence = ws.sequence_no
FROM dbo.JOB_STEP js
INNER JOIN dbo.WORKFLOW_STEP ws ON ws.id = js.workflow_step_id;
""");

    protected override void Down(MigrationBuilder migrationBuilder) { }
}
