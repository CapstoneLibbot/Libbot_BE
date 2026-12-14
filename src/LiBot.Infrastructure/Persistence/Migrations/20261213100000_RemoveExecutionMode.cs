using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261213100000_RemoveExecutionMode")]
[DbContext(typeof(LiBotDbContext))]
public sealed class RemoveExecutionMode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
-- Drop JOB.execution_mode (and its default constraint).
DECLARE @constraint sysname, @drop nvarchar(max);
SELECT @constraint = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID(N'dbo.JOB') AND c.name = N'execution_mode';
IF @constraint IS NOT NULL
BEGIN
    SET @drop = N'ALTER TABLE dbo.JOB DROP CONSTRAINT ' + QUOTENAME(@constraint);
    EXEC sys.sp_executesql @drop;
END;
IF COL_LENGTH(N'dbo.JOB', N'execution_mode') IS NOT NULL
    ALTER TABLE dbo.JOB DROP COLUMN execution_mode;

-- Strip the execution_mode payload entry / placeholder from workflow step configuration.
DECLARE @table sysname, @sql nvarchar(max);
DECLARE steps CURSOR LOCAL FAST_FORWARD FOR
    SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN (N'WORKFLOW_STEP', N'JOB_STEP');
OPEN steps;
FETCH NEXT FROM steps INTO @table;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'
UPDATE dbo.' + QUOTENAME(@table) + N'
SET configuration = REPLACE(REPLACE(REPLACE(REPLACE(configuration,
    N'',"execution_mode":"${execution_mode}"'', N''''),
    N'',"execution_mode": "${execution_mode}"'', N''''),
    N'',"execution_mode":"real"'', N''''),
    N''"execution_mode":"${execution_mode}",'', N'''')
WHERE CHARINDEX(N''execution_mode'', configuration) > 0;
UPDATE dbo.' + QUOTENAME(@table) + N'
SET configuration = REPLACE(REPLACE(configuration, N''"execution_mode": "${execution_mode}",'', N''''), N''"execution_mode":"real",'', N'''')
WHERE CHARINDEX(N''execution_mode'', configuration) > 0;';
    EXEC sys.sp_executesql @sql;
    FETCH NEXT FROM steps INTO @table;
END;
CLOSE steps;
DEALLOCATE steps;
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("execution_mode was removed permanently; restore the database backup to recover it.");
}
