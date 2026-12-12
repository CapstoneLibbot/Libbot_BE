using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261212100000_InventoryDetailProcessingStatus")]
[DbContext(typeof(LiBotDbContext))]
public sealed class InventoryDetailProcessingStatus : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ALTER COLUMN [Result] nvarchar(max) NULL;
UPDATE dbo.INVENTORY_REPORT_DETAIL
SET [Result] = CASE WHEN UPPER([Status]) IN ('PROCESS', 'COMPLETE', 'FAIL') THEN [Result]
                    WHEN ISJSON([Result]) = 1 AND LEFT(LTRIM([Result]), 1) = '{'
                    THEN JSON_MODIFY([Result], '$.legacy_detail_status', [Status])
                    ELSE (SELECT [Status] AS legacy_detail_status, [Result] AS legacy_result FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)
               END,
    [Status] = CASE UPPER([Status])
        WHEN 'PROCESS' THEN N'Process' WHEN '1' THEN N'Process'
        WHEN 'FAIL' THEN N'Fail' WHEN 'FAILED' THEN N'Fail' WHEN '3' THEN N'Fail'
        ELSE N'Complete' END;
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Restore inventory detail status from backup to reverse this migration.");
}
