using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261201120000_SimplifyPatrolReport")]
[DbContext(typeof(LiBotDbContext))]
public sealed class SimplifyPatrolReport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF OBJECT_ID(N'dbo.PATROL_REPORT', N'U') IS NULL
    THROW 51062, 'The PATROL_REPORT table is missing; apply the logical ERD migrations first.', 1;

DECLARE @columns TABLE (name sysname NOT NULL PRIMARY KEY);
INSERT INTO @columns (name) VALUES
    (N'map_id'), (N'runtime_id'), (N'execution_id'),
    (N'started_at'), (N'completed_at'), (N'duration_sec'), (N'duration_seconds'),
    (N'planned_endpoint_count'), (N'visited_endpoint_count'), (N'skipped_endpoint_count'),
    (N'endpoint_capture_count'), (N'capture_failure_count'),
    (N'total_path_count'), (N'covered_path_count'), (N'coverage_percent'),
    (N'observation_count'), (N'warning_count'), (N'obstacle_count'),
    (N'leaning_book_count'), (N'fallen_book_count'), (N'other_warning_count'),
    (N'MapId'), (N'RuntimeId'), (N'ExecutionId'),
    (N'StartedAt'), (N'CompletedAt'), (N'DurationSec'), (N'DurationSeconds'),
    (N'PlannedEndpointCount'), (N'VisitedEndpointCount'), (N'SkippedEndpointCount'),
    (N'EndpointCaptureCount'), (N'CaptureFailureCount'),
    (N'TotalPathCount'), (N'CoveredPathCount'), (N'CoveragePercent'),
    (N'ObservationCount'), (N'WarningCount'), (N'ObstacleCount'),
    (N'LeaningBookCount'), (N'FallenBookCount'), (N'OtherWarningCount');

DECLARE @column sysname;
DECLARE @constraint sysname;
DECLARE @sql nvarchar(max);
DECLARE patrol_columns CURSOR LOCAL FAST_FORWARD FOR SELECT name FROM @columns;
OPEN patrol_columns;
FETCH NEXT FROM patrol_columns INTO @column;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF COL_LENGTH(N'dbo.PATROL_REPORT', @column) IS NOT NULL
    BEGIN
        SELECT @constraint = dc.name
        FROM sys.default_constraints dc
        INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
        WHERE dc.parent_object_id = OBJECT_ID(N'dbo.PATROL_REPORT') AND c.name = @column;

        IF @constraint IS NOT NULL
        BEGIN
            SET @sql = N'ALTER TABLE dbo.PATROL_REPORT DROP CONSTRAINT ' + QUOTENAME(@constraint);
            EXEC sys.sp_executesql @sql;
            SET @constraint = NULL;
        END;

        SET @sql = N'ALTER TABLE dbo.PATROL_REPORT DROP COLUMN ' + QUOTENAME(@column);
        EXEC sys.sp_executesql @sql;
    END;
    FETCH NEXT FROM patrol_columns INTO @column;
END;
CLOSE patrol_columns;
DEALLOCATE patrol_columns;
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("THROW 51063, 'Restore the database backup to reverse patrol report simplification.', 1;");
}
