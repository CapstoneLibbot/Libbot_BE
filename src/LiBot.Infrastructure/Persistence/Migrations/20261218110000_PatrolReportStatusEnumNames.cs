using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261218110000_PatrolReportStatusEnumNames")]
[DbContext(typeof(LiBotDbContext))]
public sealed class PatrolReportStatusEnumNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF EXISTS (SELECT 1 FROM dbo.PATROL_REPORT
    WHERE UPPER(LTRIM(RTRIM([status]))) NOT IN
        (N'IN_PROGRESS', N'PROCESS', N'1', N'COMPLETED', N'COMPLETE', N'2',
         N'FAILED', N'FAIL', N'3', N'PARTIAL', N'PARTIALLYCOMPLETED', N'4'))
    THROW 51080, 'PATROL_REPORT contains an unknown status; resolve it before migration.', 1;

DECLARE @defaultName sysname;
SELECT @defaultName = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID(N'dbo.PATROL_REPORT') AND c.name = N'status';
IF @defaultName IS NOT NULL
BEGIN
    DECLARE @dropDefault nvarchar(max) = N'ALTER TABLE dbo.PATROL_REPORT DROP CONSTRAINT ' + QUOTENAME(@defaultName);
    EXEC sys.sp_executesql @dropDefault;
END;

ALTER TABLE dbo.PATROL_REPORT ALTER COLUMN [status] nvarchar(20) NOT NULL;
UPDATE dbo.PATROL_REPORT SET [status] = CASE UPPER(LTRIM(RTRIM([status])))
    WHEN N'IN_PROGRESS' THEN N'Process' WHEN N'PROCESS' THEN N'Process' WHEN N'1' THEN N'Process'
    WHEN N'COMPLETED' THEN N'Complete' WHEN N'COMPLETE' THEN N'Complete' WHEN N'2' THEN N'Complete'
    WHEN N'FAILED' THEN N'Fail' WHEN N'FAIL' THEN N'Fail' WHEN N'3' THEN N'Fail'
    WHEN N'PARTIAL' THEN N'PartiallyCompleted' WHEN N'PARTIALLYCOMPLETED' THEN N'PartiallyCompleted'
    WHEN N'4' THEN N'PartiallyCompleted' END;
ALTER TABLE dbo.PATROL_REPORT ADD CONSTRAINT DF_PATROL_REPORT_status DEFAULT N'Complete' FOR [status];

-- Preserve report contents while converting an existing JSON status, when present.
UPDATE dbo.PATROL_REPORT
SET [Data] = JSON_MODIFY([Data], '$.status', CASE UPPER(JSON_VALUE([Data], '$.status'))
    WHEN N'IN_PROGRESS' THEN N'Process' WHEN N'PROCESS' THEN N'Process'
    WHEN N'COMPLETED' THEN N'Complete' WHEN N'COMPLETE' THEN N'Complete'
    WHEN N'FAILED' THEN N'Fail' WHEN N'FAIL' THEN N'Fail'
    WHEN N'PARTIAL' THEN N'PartiallyCompleted' WHEN N'PARTIALLYCOMPLETED' THEN N'PartiallyCompleted' END)
WHERE ISJSON([Data]) = 1 AND LEFT(LTRIM([Data]), 1) = '{'
    AND UPPER(JSON_VALUE(CASE WHEN ISJSON([Data]) = 1 THEN [Data] ELSE N'{}' END, '$.status')) IN
        (N'IN_PROGRESS', N'PROCESS', N'COMPLETED', N'COMPLETE', N'FAILED', N'FAIL', N'PARTIAL', N'PARTIALLYCOMPLETED');
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Restore patrol report statuses from backup to reverse this migration.");
}
