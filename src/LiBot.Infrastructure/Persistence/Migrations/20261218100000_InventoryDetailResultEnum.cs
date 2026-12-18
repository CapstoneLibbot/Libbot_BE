using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261218100000_InventoryDetailResultEnum")]
[DbContext(typeof(LiBotDbContext))]
public sealed class InventoryDetailResultEnum : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Retain the old payload for audit and recovery, including tilt information.
        migrationBuilder.Sql("EXEC sys.sp_rename N'dbo.INVENTORY_REPORT_DETAIL.Result', N'ResultLegacy', N'COLUMN';");
        migrationBuilder.Sql("ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ADD [Result] nvarchar(20) NULL;");
        migrationBuilder.Sql("""

UPDATE dbo.INVENTORY_REPORT_DETAIL
SET [Result] = CASE UPPER(LTRIM(RTRIM(COALESCE(
    CASE WHEN ISJSON([ResultLegacy]) = 1 AND LEFT(LTRIM([ResultLegacy]), 1) = '{'
        THEN COALESCE(JSON_VALUE([ResultLegacy], '$.status'), JSON_VALUE([ResultLegacy], '$.Status'),
                      JSON_VALUE([ResultLegacy], '$.legacy_detail_status')) END,
    [ResultLegacy]))))
    WHEN 'AVAILABLE' THEN N'Available' WHEN '1' THEN N'Available'
    WHEN 'MISPLACED' THEN N'Misplaced' WHEN '2' THEN N'Misplaced'
    WHEN 'MISSING' THEN N'Missing' WHEN '3' THEN N'Missing'
    ELSE NULL END;

ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ADD CONSTRAINT CK_INVENTORY_REPORT_DETAIL_Result
    CHECK ([Result] IS NULL OR [Result] IN (N'Available', N'Misplaced', N'Missing'));
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Restore inventory detail results from backup to reverse this migration.");
}
