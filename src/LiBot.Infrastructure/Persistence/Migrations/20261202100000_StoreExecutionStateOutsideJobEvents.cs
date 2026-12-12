using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261202100000_StoreExecutionStateOutsideJobEvents")]
[DbContext(typeof(LiBotDbContext))]
public sealed class StoreExecutionStateOutsideJobEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH(N'dbo.JOB_TASK', N'description') IS NULL
    ALTER TABLE dbo.JOB_TASK ADD [description] nvarchar(max) NULL;
IF COL_LENGTH(N'dbo.JOB_TASK', N'execution_state') IS NULL
    ALTER TABLE dbo.JOB_TASK ADD [execution_state] nvarchar(max) NULL;
IF COL_LENGTH(N'dbo.JOB_TASK', N'initial_context') IS NULL
    ALTER TABLE dbo.JOB_TASK ADD [initial_context] nvarchar(max) NULL;
IF COL_LENGTH(N'dbo.JOB_TASK', N'started_at_utc') IS NULL
    ALTER TABLE dbo.JOB_TASK ADD [started_at_utc] datetime2 NULL;
IF COL_LENGTH(N'dbo.JOB_TASK', N'completed_at_utc') IS NULL
    ALTER TABLE dbo.JOB_TASK ADD [completed_at_utc] datetime2 NULL;
IF COL_LENGTH(N'dbo.JOB_STEP', N'runtime_data') IS NULL
    ALTER TABLE dbo.JOB_STEP ADD [runtime_data] nvarchar(max) NULL;
""");

        migrationBuilder.Sql("""
;WITH TaskStates AS
(
    SELECT task.Id AS JobTaskId,
           COALESCE(JSON_VALUE(jobEvent.Data, '$.data.description'),
                    JSON_VALUE(JSON_VALUE(jobEvent.Data, '$.data'), '$.description')) AS Description,
           COALESCE(JSON_VALUE(jobEvent.Data, '$.data.executionState'),
                    JSON_VALUE(JSON_VALUE(jobEvent.Data, '$.data'), '$.executionState')) AS ExecutionState,
           COALESCE(JSON_VALUE(jobEvent.Data, '$.data.startedAtUtc'),
                    JSON_VALUE(JSON_VALUE(jobEvent.Data, '$.data'), '$.startedAtUtc')) AS StartedAtUtc,
           COALESCE(JSON_VALUE(jobEvent.Data, '$.data.completedAtUtc'),
                    JSON_VALUE(JSON_VALUE(jobEvent.Data, '$.data'), '$.completedAtUtc')) AS CompletedAtUtc,
           ROW_NUMBER() OVER (PARTITION BY task.Id ORDER BY jobEvent.event_time DESC, jobEvent.Id DESC) AS RowNumber
    FROM dbo.JOB_TASK AS task
    JOIN dbo.JOB_STEP AS step ON step.job_task_id = task.Id
    JOIN dbo.JOB_EVENT AS jobEvent ON jobEvent.job_step_id = step.Id
    WHERE JSON_VALUE(jobEvent.Data, '$.event_type') = N'__JOB_TASK_STATE'
)
UPDATE task
   SET description = COALESCE(task.description, state.Description),
       execution_state = COALESCE(task.execution_state, state.ExecutionState),
       started_at_utc = COALESCE(task.started_at_utc, TRY_CONVERT(datetime2, state.StartedAtUtc)),
       completed_at_utc = COALESCE(task.completed_at_utc, TRY_CONVERT(datetime2, state.CompletedAtUtc))
FROM dbo.JOB_TASK AS task
JOIN TaskStates AS state ON state.JobTaskId = task.Id AND state.RowNumber = 1;

;WITH InitialContexts AS
(
    SELECT task.Id AS JobTaskId,
           COALESCE(JSON_VALUE(jobEvent.Data, '$.data'),
                    JSON_VALUE(JSON_VALUE(jobEvent.Data, '$.data'), '$.data')) AS InitialContext,
           ROW_NUMBER() OVER (PARTITION BY task.job_id ORDER BY jobEvent.event_time DESC, jobEvent.Id DESC) AS RowNumber
    FROM dbo.JOB_TASK AS task
    JOIN dbo.JOB_STEP AS step ON step.job_task_id = task.Id
    JOIN dbo.JOB_EVENT AS jobEvent ON jobEvent.job_step_id = step.Id
    WHERE JSON_VALUE(jobEvent.Data, '$.event_type') = N'WORKFLOW_INITIAL_CONTEXT'
)
UPDATE task
   SET initial_context = COALESCE(task.initial_context, context.InitialContext)
FROM dbo.JOB_TASK AS task
JOIN InitialContexts AS context ON context.JobTaskId = task.Id AND context.RowNumber = 1;
""");

        migrationBuilder.Sql("""
-- The step callback is the only event retained in JOB_EVENT for each step.
UPDATE jobEvent
   SET Data = JSON_MODIFY(jobEvent.Data, '$.event_type', UPPER(step.step_type))
FROM dbo.JOB_EVENT AS jobEvent
JOIN dbo.JOB_STEP AS step ON step.Id = jobEvent.job_step_id
WHERE JSON_VALUE(jobEvent.Data, '$.event_type') = N'WORKFLOW_STEP';

-- Move historical action data to one JSON collection on its JOB_STEP row before removing its event rows.
UPDATE step
   SET runtime_data = COALESCE((
       SELECT COALESCE(JSON_VALUE(jobEvent.Data, '$.event_type'), N'LEGACY') AS [event_type],
              CASE WHEN ISJSON(jobEvent.Data) = 1 THEN
                  (SELECT TOP (1) [value] FROM OPENJSON(jobEvent.Data) WHERE [key] = N'data')
                   ELSE jobEvent.Data END AS [data]
       FROM dbo.JOB_EVENT AS jobEvent
       WHERE jobEvent.job_step_id = step.Id
         AND COALESCE(JSON_VALUE(jobEvent.Data, '$.event_type'), N'LEGACY')
                NOT IN (N'__JOB_TASK_STATE', N'WORKFLOW_INITIAL_CONTEXT')
         AND UPPER(COALESCE(JSON_VALUE(jobEvent.Data, '$.event_type'), N'LEGACY')) <> UPPER(step.step_type)
       ORDER BY jobEvent.event_time, jobEvent.Id
       FOR JSON PATH
   ), N'[]')
FROM dbo.JOB_STEP AS step;

DELETE jobEvent
FROM dbo.JOB_EVENT AS jobEvent
JOIN dbo.JOB_STEP AS step ON step.Id = jobEvent.job_step_id
WHERE UPPER(COALESCE(JSON_VALUE(jobEvent.Data, '$.event_type'), N'LEGACY'))
    <> UPPER(step.step_type);
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("THROW 51053, 'Restore the database backup to reverse job event normalization.', 1;");
}
