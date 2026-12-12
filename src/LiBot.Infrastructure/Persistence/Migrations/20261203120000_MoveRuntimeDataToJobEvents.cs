using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261203120000_MoveRuntimeDataToJobEvents")]
[DbContext(typeof(LiBotDbContext))]
public sealed class MoveRuntimeDataToJobEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // EF runs this migration in a transaction. Keep writers stopped until
        // the application and migration have both been deployed.
        migrationBuilder.Sql("""
-- Prevent concurrent changes while validating and transferring the rows.
DECLARE @lockedRows bigint;
SELECT @lockedRows = COUNT_BIG(*) FROM dbo.JOB_STEP WITH (TABLOCKX, HOLDLOCK);
SELECT @lockedRows = COUNT_BIG(*) FROM dbo.JOB_EVENT WITH (TABLOCKX, HOLDLOCK);

IF EXISTS (
    SELECT 1 FROM dbo.JOB_STEP
    WHERE runtime_data IS NOT NULL
      AND (ISJSON(runtime_data) <> 1 OR
           LEFT(LTRIM(REPLACE(REPLACE(REPLACE(runtime_data, NCHAR(9), N' '), NCHAR(10), N' '), NCHAR(13), N' ')), 1) <> N'[')
)
    THROW 51054, 'JOB_STEP.runtime_data must contain a JSON array before migration.', 1;

IF EXISTS (
    SELECT 1
    FROM dbo.JOB_STEP AS step
    CROSS APPLY OPENJSON(COALESCE(step.runtime_data, N'[]')) AS item
    WHERE item.[type] <> 5
       OR (SELECT COUNT(*)
           FROM OPENJSON(CASE WHEN item.[type] = 5 THEN item.[value] ELSE N'{}' END) AS field
           WHERE field.[key] = N'event_type' AND field.[type] = 1
             AND LEN(LTRIM(RTRIM(field.[value]))) > 0) <> 1
)
    THROW 51055, 'Every runtime_data item must be an object with a nonempty event_type.', 1;

-- Historical items have no event timestamp. The synthetic timestamps are
-- migration time plus the array index, preserving order within each step.
DECLARE @migrationTime datetime2(7) = SYSUTCDATETIME();
INSERT INTO dbo.JOB_EVENT (Id, job_step_id, event_time, Data)
SELECT NEWID(), step.Id,
       DATEADD(microsecond, CONVERT(int, item.[key]), @migrationTime), item.[value]
FROM dbo.JOB_STEP AS step
CROSS APPLY OPENJSON(COALESCE(step.runtime_data, N'[]')) AS item;

ALTER TABLE dbo.JOB_STEP DROP COLUMN runtime_data;
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("THROW 51056, 'Restore the database backup to reverse the job event migration.', 1;");
}
