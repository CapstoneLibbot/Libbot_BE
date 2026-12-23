using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261223150000_UpdateGuidanceWorkflowStepsTo7Steps")]
[DbContext(typeof(LiBotDbContext))]
public sealed class UpdateGuidanceWorkflowStepsTo7Steps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
DECLARE @BookWorkflowId uniqueidentifier = (
    SELECT TOP 1 w.id
    FROM dbo.WORKFLOW w
    WHERE w.code = N'SEARCH_AND_GUIDE_TO_BOOK' AND w.status = N'Active'
);

IF @BookWorkflowId IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM dbo.WORKFLOW_STEP s
    WHERE s.workflow_id = @BookWorkflowId AND s.sequence_no = 1 AND s.step_type = N'NOTIFY'
)
BEGIN
    DELETE FROM dbo.WORKFLOW_STEP WHERE workflow_id = @BookWorkflowId;

    INSERT INTO dbo.WORKFLOW_STEP (id, workflow_id, sequence_no, step_type, name, description, configuration, created_at)
    VALUES
        (NEWID(), @BookWorkflowId, 1, N'NOTIFY', N'Thông báo bắt đầu dẫn đường', NULL,
            N'{"id":"1","type":"NOTIFY","name":"Thông báo bắt đầu dẫn đường","params":{"channel":"SPEAKER_TTS","content":"Mời bạn đi theo tôi."},"output_mapping":{},"transitions":{"on_success":"2","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @BookWorkflowId, 2, N'WAIT', N'Chờ đọc thông báo bắt đầu', NULL,
            N'{"id":"2","type":"WAIT","name":"Chờ đọc thông báo bắt đầu","params":{"duration_sec":2},"output_mapping":{},"transitions":{"on_success":"3","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @BookWorkflowId, 3, N'MOVE', N'Di chuyển đến kệ sách', NULL,
            N'{"id":"3","type":"MOVE","name":"Di chuyển đến kệ sách","params":{"target":"${endpoint}"},"output_mapping":{"move_status":"move_status","final_pose":"current_pose"},"transitions":{"on_success":"4","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @BookWorkflowId, 4, N'NOTIFY', N'Thông báo đã đến kệ sách', NULL,
            N'{"id":"4","type":"NOTIFY","name":"Thông báo đã đến kệ sách","params":{"channel":"SPEAKER_TTS","content":"Đã đến vị trí sách cần tìm."},"output_mapping":{},"transitions":{"on_success":"5","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @BookWorkflowId, 5, N'WAIT', N'Chờ đọc thông báo tới nơi', NULL,
            N'{"id":"5","type":"WAIT","name":"Chờ đọc thông báo tới nơi","params":{"duration_sec":4},"output_mapping":{},"transitions":{"on_success":"6","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @BookWorkflowId, 6, N'END', N'Kết thúc thành công', NULL,
            N'{"id":"6","type":"END","name":"Kết thúc thành công","params":{"result_status":"SUCCEEDED","message":"Đã dẫn đến vị trí sách."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @BookWorkflowId, 7, N'END', N'Kết thúc thất bại', NULL,
            N'{"id":"7","type":"END","name":"Kết thúc thất bại","params":{"result_status":"FAILED","message":"Không hoàn thành dẫn đường đến sách."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME());
END

DECLARE @FacilityWorkflowId uniqueidentifier = (
    SELECT TOP 1 w.id
    FROM dbo.WORKFLOW w
    WHERE w.code = N'SEARCH_AND_GUIDE_TO_FACILITY' AND w.status = N'Active'
);

IF @FacilityWorkflowId IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM dbo.WORKFLOW_STEP s
    WHERE s.workflow_id = @FacilityWorkflowId AND s.sequence_no = 1 AND s.step_type = N'NOTIFY'
)
BEGIN
    DELETE FROM dbo.WORKFLOW_STEP WHERE workflow_id = @FacilityWorkflowId;

    INSERT INTO dbo.WORKFLOW_STEP (id, workflow_id, sequence_no, step_type, name, description, configuration, created_at)
    VALUES
        (NEWID(), @FacilityWorkflowId, 1, N'NOTIFY', N'Thông báo bắt đầu dẫn đường', NULL,
            N'{"id":"1","type":"NOTIFY","name":"Thông báo bắt đầu dẫn đường","params":{"channel":"SPEAKER_TTS","content":"Mời bạn đi theo tôi."},"output_mapping":{},"transitions":{"on_success":"2","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @FacilityWorkflowId, 2, N'WAIT', N'Chờ đọc thông báo bắt đầu', NULL,
            N'{"id":"2","type":"WAIT","name":"Chờ đọc thông báo bắt đầu","params":{"duration_sec":2},"output_mapping":{},"transitions":{"on_success":"3","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @FacilityWorkflowId, 3, N'MOVE', N'Di chuyển đến khu vực', NULL,
            N'{"id":"3","type":"MOVE","name":"Di chuyển đến khu vực","params":{"target":"${endpoint}"},"output_mapping":{"move_status":"move_status","final_pose":"current_pose"},"transitions":{"on_success":"4","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @FacilityWorkflowId, 4, N'NOTIFY', N'Thông báo đã đến khu vực', NULL,
            N'{"id":"4","type":"NOTIFY","name":"Thông báo đã đến khu vực","params":{"channel":"SPEAKER_TTS","content":"Đã đến khu vực cần tìm."},"output_mapping":{},"transitions":{"on_success":"5","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @FacilityWorkflowId, 5, N'WAIT', N'Chờ đọc thông báo tới nơi', NULL,
            N'{"id":"5","type":"WAIT","name":"Chờ đọc thông báo tới nơi","params":{"duration_sec":4},"output_mapping":{},"transitions":{"on_success":"6","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @FacilityWorkflowId, 6, N'END', N'Kết thúc thành công', NULL,
            N'{"id":"6","type":"END","name":"Kết thúc thành công","params":{"result_status":"SUCCEEDED","message":"Đã dẫn đến khu vực."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @FacilityWorkflowId, 7, N'END', N'Kết thúc thất bại', NULL,
            N'{"id":"7","type":"END","name":"Kết thúc thất bại","params":{"result_status":"FAILED","message":"Không hoàn thành dẫn đường đến khu vực."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME());
END
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore workflow definitions from backup to reverse this migration.");
}
