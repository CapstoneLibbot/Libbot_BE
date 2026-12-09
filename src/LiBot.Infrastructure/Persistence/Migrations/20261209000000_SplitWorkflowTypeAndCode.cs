using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261209000000_SplitWorkflowTypeAndCode")]
[DbContext(typeof(LiBotDbContext))]
public sealed class SplitWorkflowTypeAndCode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH(N'dbo.WORKFLOW', N'Code') IS NULL
BEGIN
    ALTER TABLE dbo.[WORKFLOW] ADD [Code] nvarchar(100) NULL;
END
""");

        migrationBuilder.Sql("""
UPDATE dbo.[WORKFLOW]
SET [Code] = UPPER(LTRIM(RTRIM([Type]))),
    [Type] = N'SYSTEM'
WHERE UPPER(LTRIM(RTRIM([Type]))) IN (
    N'SEARCH_AND_GUIDE_TO_BOOK',
    N'SEARCH_AND_GUIDE_TO_FACILITY',
    N'BOOKSHELF_INVENTORY',
    N'LIBRARY_PATROL',
    N'ROBOT_RETURN_AND_CHARGING'
);

UPDATE dbo.[WORKFLOW]
SET [Code] = UPPER(LTRIM(RTRIM([Type]))),
    [Type] = N'GENERAL'
WHERE [Type] IS NOT NULL
  AND LTRIM(RTRIM([Type])) <> N''
  AND UPPER(LTRIM(RTRIM([Type]))) NOT IN (N'GENERAL', N'SYSTEM', N'CUSTOM');

UPDATE dbo.[WORKFLOW]
SET [Type] = N'GENERAL'
WHERE [Type] IS NULL
   OR LTRIM(RTRIM([Type])) = N''
   OR UPPER(LTRIM(RTRIM([Type]))) = N'CUSTOM';
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH(N'dbo.WORKFLOW', N'Code') IS NOT NULL
BEGIN
    UPDATE dbo.[WORKFLOW]
    SET [Type] = [Code]
    WHERE [Type] = N'SYSTEM'
      AND [Code] IS NOT NULL
      AND LTRIM(RTRIM([Code])) <> N'';

    ALTER TABLE dbo.[WORKFLOW] DROP COLUMN [Code];
END
""");
    }
}
