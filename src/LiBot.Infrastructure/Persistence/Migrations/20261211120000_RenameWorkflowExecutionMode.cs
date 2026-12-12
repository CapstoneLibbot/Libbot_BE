using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261211120000_RenameWorkflowExecutionMode")]
[DbContext(typeof(LiBotDbContext))]
public sealed class RenameWorkflowExecutionMode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE dbo.WORKFLOW_STEP
SET configuration = REPLACE(configuration, N'${runtime_id}', N'${execution_mode}')
WHERE ISJSON(configuration) = 1 AND CHARINDEX(N'${runtime_id}', configuration) > 0;
UPDATE dbo.JOB_STEP
SET configuration = REPLACE(configuration, N'${runtime_id}', N'${execution_mode}')
WHERE ISJSON(configuration) = 1 AND CHARINDEX(N'${runtime_id}', configuration) > 0;

UPDATE dbo.WORKFLOW_STEP
SET configuration = REPLACE(configuration, N'${runtimeId}', N'${execution_mode}')
WHERE ISJSON(configuration) = 1 AND CHARINDEX(N'${runtimeId}', configuration) > 0;
UPDATE dbo.JOB_STEP
SET configuration = REPLACE(configuration, N'${runtimeId}', N'${execution_mode}')
WHERE ISJSON(configuration) = 1 AND CHARINDEX(N'${runtimeId}', configuration) > 0;

DECLARE @table sysname, @sql nvarchar(max);
DECLARE steps CURSOR LOCAL FAST_FORWARD FOR
    SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN (N'WORKFLOW_STEP', N'JOB_STEP');
OPEN steps;
FETCH NEXT FROM steps INTO @table;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'
UPDATE dbo.' + QUOTENAME(@table) + N'
SET configuration = JSON_MODIFY(JSON_MODIFY(configuration, ''$.params.payload.execution_mode'',
        COALESCE(JSON_VALUE(configuration, ''$.params.payload.execution_mode''), JSON_VALUE(configuration, ''$.params.payload.runtime_id''))),
        ''$.params.payload.runtime_id'', NULL)
WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.params.payload.runtime_id'') IS NOT NULL;
UPDATE dbo.' + QUOTENAME(@table) + N'
SET configuration = JSON_MODIFY(JSON_MODIFY(configuration, ''$.payload.execution_mode'',
        COALESCE(JSON_VALUE(configuration, ''$.payload.execution_mode''), JSON_VALUE(configuration, ''$.payload.runtime_id''))),
        ''$.payload.runtime_id'', NULL)
WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.payload.runtime_id'') IS NOT NULL;
UPDATE dbo.' + QUOTENAME(@table) + N'
SET configuration = JSON_MODIFY(JSON_MODIFY(configuration, ''$.params.payload.execution_mode'',
        COALESCE(JSON_VALUE(configuration, ''$.params.payload.execution_mode''), JSON_VALUE(configuration, ''$.params.payload.runtimeId''))),
        ''$.params.payload.runtimeId'', NULL)
WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.params.payload.runtimeId'') IS NOT NULL;
UPDATE dbo.' + QUOTENAME(@table) + N'
SET configuration = JSON_MODIFY(JSON_MODIFY(configuration, ''$.payload.execution_mode'',
        COALESCE(JSON_VALUE(configuration, ''$.payload.execution_mode''), JSON_VALUE(configuration, ''$.payload.runtimeId''))),
        ''$.payload.runtimeId'', NULL)
WHERE ISJSON(configuration) = 1 AND JSON_VALUE(CASE WHEN ISJSON(configuration) = 1 THEN configuration ELSE N''{}'' END, ''$.payload.runtimeId'') IS NOT NULL;';
    EXEC sys.sp_executesql @sql;
    FETCH NEXT FROM steps INTO @table;
END;
CLOSE steps;
DEALLOCATE steps;

UPDATE dbo.JOB
SET scope_context = JSON_MODIFY(JSON_MODIFY(scope_context, '$.execution_mode',
    COALESCE(JSON_VALUE(scope_context, '$.execution_mode'), JSON_VALUE(scope_context, '$.runtime_id'))), '$.runtime_id', NULL)
WHERE ISJSON(scope_context) = 1
  AND JSON_VALUE(CASE WHEN ISJSON(scope_context) = 1 THEN scope_context ELSE N'{}' END, '$.runtime_id') IS NOT NULL;
UPDATE dbo.JOB
SET scope_context = JSON_MODIFY(JSON_MODIFY(scope_context, '$.execution_mode',
    COALESCE(JSON_VALUE(scope_context, '$.execution_mode'), JSON_VALUE(scope_context, '$.runtimeId'))), '$.runtimeId', NULL)
WHERE ISJSON(scope_context) = 1
  AND JSON_VALUE(CASE WHEN ISJSON(scope_context) = 1 THEN scope_context ELSE N'{}' END, '$.runtimeId') IS NOT NULL;
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore the database backup to recover the original workflow configuration.");
}
