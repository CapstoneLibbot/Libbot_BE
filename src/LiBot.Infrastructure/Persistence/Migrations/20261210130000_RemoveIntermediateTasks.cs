using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210130000_RemoveIntermediateTasks")]
[DbContext(typeof(LiBotDbContext))]
public sealed class RemoveIntermediateTasks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
UPDATE j SET scope_context = COALESCE(j.scope_context, t.initial_context),
             execution_mode = COALESCE(NULLIF(t.runtime_id, N''), j.execution_mode)
FROM dbo.JOB j
CROSS APPLY (SELECT TOP (1) initial_context, runtime_id FROM dbo.JOB_TASK
             WHERE job_id = j.id ORDER BY sequence_no, id) t;

DECLARE @sql nvarchar(max) = N'';
SELECT @sql = @sql + N'ALTER TABLE ' + QUOTENAME(OBJECT_SCHEMA_NAME(f.parent_object_id)) + N'.'
    + QUOTENAME(OBJECT_NAME(f.parent_object_id)) + N' DROP CONSTRAINT ' + QUOTENAME(f.name) + N';'
FROM sys.foreign_keys f
WHERE f.parent_object_id IN (OBJECT_ID(N'dbo.JOB_TASK'), OBJECT_ID(N'dbo.WORKFLOW_TASK'))
   OR f.referenced_object_id IN (OBJECT_ID(N'dbo.JOB_TASK'), OBJECT_ID(N'dbo.WORKFLOW_TASK'));
EXEC sys.sp_executesql @sql;

ALTER TABLE dbo.JOB_STEP DROP COLUMN job_task_id;
ALTER TABLE dbo.WORKFLOW_STEP DROP COLUMN workflow_task_id;
DROP TABLE dbo.JOB_TASK;
DROP TABLE dbo.WORKFLOW_TASK;
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restoring task tables requires restoring the database backup.");
}
