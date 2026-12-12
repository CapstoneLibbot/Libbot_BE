using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210150000_BackfillInventoryReportFields")]
[DbContext(typeof(LiBotDbContext))]
public sealed class BackfillInventoryReportFields : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE report
SET scope_context = COALESCE(job.scope_context, N'{}'),
    total_tilted = CASE WHEN ISJSON(report.Data) = 1
                        THEN COALESCE(TRY_CONVERT(int, JSON_VALUE(report.Data, '$.totalLeaningBookDetections')), 0)
                        ELSE 0 END,
    status = CASE
        WHEN job.status = N'Failed' THEN 3
        WHEN job.status = N'Cancelled' THEN 4
        WHEN job.status = N'Completed' THEN
            CASE WHEN ISJSON(report.Data) = 1 THEN
                CASE WHEN JSON_VALUE(report.Data, '$.scopeComplete') = N'false' THEN 4 ELSE 2 END
            ELSE 2 END
        ELSE 1 END
FROM dbo.INVENTORY_REPORT report
INNER JOIN dbo.JOB job ON job.id = report.job_id;
""");

    protected override void Down(MigrationBuilder migrationBuilder) { }
}
