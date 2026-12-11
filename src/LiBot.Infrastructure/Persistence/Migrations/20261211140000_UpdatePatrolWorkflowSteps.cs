using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261211140000_UpdatePatrolWorkflowSteps")]
[DbContext(typeof(LiBotDbContext))]
public sealed class UpdatePatrolWorkflowSteps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
IF EXISTS (
    SELECT 1
    FROM dbo.WORKFLOW w
    WHERE w.code = N'LIBRARY_PATROL'
      AND w.status = N'Active'
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.WORKFLOW_STEP s
          WHERE s.workflow_id = w.id
            AND s.sequence_no = 3
            AND s.step_type = N'MOVE'
            AND ISJSON(s.configuration) = 1
            AND JSON_VALUE(s.configuration, '$.params.obstacle_policy') = N'REROUTE'
            AND JSON_VALUE(s.configuration, '$.params.scan_while_moving') = N'false'
      )
)
BEGIN
    UPDATE dbo.WORKFLOW
    SET status = N'Inactive'
    WHERE code = N'LIBRARY_PATROL' AND status = N'Active';

    DECLARE @NewWorkflowId uniqueidentifier = NEWID();

    INSERT INTO dbo.WORKFLOW (id, name, description, type, code, status, create_at)
    VALUES (
        @NewWorkflowId,
        N'Library Patrol',
        N'Patrol an ordered set of active map endpoints using Nav2 MPPI obstacle avoidance, capture endpoint photos, record route coverage and notify librarians.',
        N'SYSTEM',
        N'LIBRARY_PATROL',
        N'Active',
        SYSUTCDATETIME()
    );

    INSERT INTO dbo.WORKFLOW_STEP (id, workflow_id, sequence_no, step_type, name, description, configuration, created_at)
    VALUES
        (NEWID(), @NewWorkflowId, 1, N'PROCESS_DATA', N'PATROL_SCOPE', NULL,
            N'{"id":"P10","type":"PROCESS_DATA","name":"PATROL_SCOPE","params":{"action":"PATROL_SCOPE","payload":{"job_id":"${job_id}","execution_mode":"${execution_mode}","map_id":"${map_id}","floor_id":"${floor_id}","scope_type":"${scope_type}","target_endpoints":"${target_endpoints}"}},"output_mapping":{"data.map_id":"map_id","data.floor_id":"floor_id","data.scope_type":"scope_type","data.target_endpoints":"target_endpoints"},"transitions":{"on_success":"P20","on_error":"P85"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 2, N'PROCESS_DATA', N'BUILD_PATROL_COVERAGE_PLAN', NULL,
            N'{"id":"P20","type":"PROCESS_DATA","name":"BUILD_PATROL_COVERAGE_PLAN","params":{"action":"BUILD_PATROL_COVERAGE_PLAN","payload":{"job_id":"${job_id}","execution_mode":"${execution_mode}","map_id":"${map_id}","target_endpoints":"${target_endpoints}","remaining_paths":"${remaining_paths}","current_pose":"${current_pose}"}},"output_mapping":{"data.current_endpoint":"current_endpoint","data.next_endpoint":"next_endpoint","data.current_path":"current_path","data.remaining_paths":"remaining_paths","data.remaining_paths_count":"remaining_paths_count","data.total_paths":"total_paths"},"transitions":{"on_success":"P30","on_error":"P85"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 3, N'MOVE', N'MOVE_TO_PATROL_ENDPOINT', NULL,
            N'{"id":"P30","type":"MOVE","name":"MOVE_TO_PATROL_ENDPOINT","params":{"target":"${current_path.target}","path_id":"${current_path.path_id}","speed_mode":"PATROL","scan_while_moving":false,"obstacle_policy":"REROUTE","continue_on_failure":true,"timeout_sec":180},"output_mapping":{"actual_distance_m":"actual_distance_m","move_status":"move_status","message":"move_message","final_pose":"current_pose"},"transitions":{"on_success":"P35","on_error":"P35","on_timeout":"P35"},"policy":{"max_attempts":1,"timeout_sec":180}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 4, N'PROCESS_DATA', N'CAPTURE_PATROL_ENDPOINT', NULL,
            N'{"id":"P35","type":"PROCESS_DATA","name":"CAPTURE_PATROL_ENDPOINT","params":{"action":"CAPTURE_PATROL_ENDPOINT","payload":{"job_id":"${job_id}","execution_mode":"${execution_mode}","path_id":"${current_path.path_id}","endpoint_id":"${current_path.target.endpoint_id}","endpoint_name":"${current_path.target.name}","move_status":"${move_status}"}},"output_mapping":{"data":"endpoint_capture"},"transitions":{"on_success":"P50","on_error":"P50"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 5, N'PROCESS_DATA', N'UPDATE_PATH_COVERAGE', NULL,
            N'{"id":"P50","type":"PROCESS_DATA","name":"UPDATE_PATH_COVERAGE","params":{"action":"UPDATE_PATH_COVERAGE","payload":{"job_id":"${job_id}","execution_mode":"${execution_mode}","planned_path_count":"${total_paths}","path_id":"${current_path.path_id}","from_endpoint_id":"${current_path.from_endpoint.endpoint_id}","from_endpoint_name":"${current_path.from_endpoint.name}","to_endpoint_id":"${current_path.target.endpoint_id}","to_endpoint_name":"${current_path.target.name}","status":"AUTO","move_status":"${move_status}","move_message":"${move_message}","actual_distance_m":"${actual_distance_m}","remaining_paths":"${remaining_paths}"}},"output_mapping":{"data.coverage":"patrol_coverage","data.remaining_paths":"remaining_paths","data.remaining_paths_count":"remaining_paths_count"},"transitions":{"on_success":"P60","on_error":"P85"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 6, N'EVALUATE', N'CHECK_REMAINING_PATROL_PATHS', NULL,
            N'{"id":"P60","type":"EVALUATE","name":"CHECK_REMAINING_PATROL_PATHS","params":{"left":"${remaining_paths_count}","operator":"GREATER_THAN","right":0},"output_mapping":{},"transitions":{"on_true":"P20","on_false":"P70","on_error":"P85"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 7, N'PROCESS_DATA', N'GENERATE_PATROL_REPORT', NULL,
            N'{"id":"P70","type":"PROCESS_DATA","name":"GENERATE_PATROL_REPORT","params":{"action":"GENERATE_PATROL_REPORT","payload":{"job_id":"${job_id}","execution_mode":"${execution_mode}","map_id":"${map_id}","floor_id":"${floor_id}","target_endpoints":"${target_endpoints}","status":"COMPLETED"}},"output_mapping":{"data":"patrol_report"},"transitions":{"on_success":"P80","on_error":"P85"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 8, N'NOTIFY', N'NOTIFY_PATROL_COMPLETED', NULL,
            N'{"id":"P80","type":"NOTIFY","name":"NOTIFY_PATROL_COMPLETED","params":{"channel":"LIBRARIAN_WS","event_type":"PATROL_COMPLETED","content":"Library patrol completed.","payload":"${patrol_report}"},"output_mapping":{},"transitions":{"on_success":"P90","on_error":"P85"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 9, N'END', N'PATROL_SUCCEEDED', NULL,
            N'{"id":"P90","type":"END","name":"PATROL_SUCCEEDED","params":{"result_status":"SUCCEEDED","output":{"report":"${patrol_report}","coverage":"${patrol_coverage}"}},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 10, N'PROCESS_DATA', N'GENERATE_PARTIAL_PATROL_REPORT', NULL,
            N'{"id":"P85","type":"PROCESS_DATA","name":"GENERATE_PARTIAL_PATROL_REPORT","params":{"action":"GENERATE_PATROL_REPORT","payload":{"job_id":"${job_id}","execution_mode":"${execution_mode}","map_id":"${map_id}","floor_id":"${floor_id}","target_endpoints":"${target_endpoints}","status":"FAILED"}},"output_mapping":{"data":"patrol_report"},"transitions":{"on_success":"P86","on_error":"P86"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 11, N'NOTIFY', N'NOTIFY_PATROL_FAILED', NULL,
            N'{"id":"P86","type":"NOTIFY","name":"NOTIFY_PATROL_FAILED","params":{"channel":"LIBRARIAN_WS","event_type":"PATROL_FAILED","content":"Library patrol failed. Check the job error and incomplete route.","payload":"${patrol_report}"},"output_mapping":{},"transitions":{"on_success":"P99","on_error":"P99"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 12, N'END', N'PATROL_FAILED', NULL,
            N'{"id":"P99","type":"END","name":"PATROL_FAILED","params":{"result_status":"FAILED","message":"Library patrol did not complete."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME());
END
""");
}
