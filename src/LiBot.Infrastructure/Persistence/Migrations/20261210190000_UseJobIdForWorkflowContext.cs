using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210190000_UseJobIdForWorkflowContext")]
[DbContext(typeof(LiBotDbContext))]
public sealed class UseJobIdForWorkflowContext : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE dbo.JOB SET scope_context = JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(
    scope_context, '$.execution_id', NULL), '$.executionId', NULL), '$.task_id', NULL), '$.taskId', NULL)
WHERE ISJSON(scope_context) = 1;

UPDATE report SET scope_context = job.scope_context
FROM dbo.INVENTORY_REPORT report
INNER JOIN dbo.JOB job ON job.id = report.job_id;

DECLARE @table sysname, @sql nvarchar(max);
DECLARE tables_to_update CURSOR LOCAL FAST_FORWARD FOR
    SELECT name FROM sys.tables WHERE name IN (N'WORKFLOW_STEP', N'JOB_STEP');
OPEN tables_to_update;
FETCH NEXT FROM tables_to_update INTO @table;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'UPDATE dbo.' + QUOTENAME(@table) + N' SET configuration = JSON_MODIFY(configuration, ''$.params.payload.execution_id'', NULL)
      WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.params.payload.execution_id'') IS NOT NULL;
    UPDATE dbo.' + QUOTENAME(@table) + N' SET configuration = JSON_MODIFY(configuration, ''$.payload.execution_id'', NULL)
      WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.payload.execution_id'') IS NOT NULL;
    UPDATE dbo.' + QUOTENAME(@table) + N' SET configuration = JSON_MODIFY(JSON_MODIFY(configuration, ''$.params.payload.job_id'', ''${job_id}''), ''$.params.payload.task_id'', NULL)
      WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.params.payload.task_id'') IS NOT NULL;
    UPDATE dbo.' + QUOTENAME(@table) + N' SET configuration = JSON_MODIFY(JSON_MODIFY(configuration, ''$.payload.job_id'', ''${job_id}''), ''$.payload.task_id'', NULL)
      WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.payload.task_id'') IS NOT NULL;';
    EXEC sys.sp_executesql @sql;
    FETCH NEXT FROM tables_to_update INTO @table;
END;
CLOSE tables_to_update;
DEALLOCATE tables_to_update;
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore the database backup to recover removed legacy identifiers.");
}
