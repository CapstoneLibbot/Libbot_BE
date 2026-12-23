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
IF EXISTS (
    SELECT 1
    FROM dbo.WORKFLOW w
    WHERE w.code = N'SEARCH_AND_GUIDE_TO_BOOK'
      AND w.status = N'Active'
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.WORKFLOW_STEP s
          WHERE s.workflow_id = w.id
            AND s.sequence_no = 1
            AND s.step_type = N'NOTIFY'
      )
)
BEGIN
    UPDATE dbo.WORKFLOW
    SET status = N'Inactive'
    WHERE code = N'SEARCH_AND_GUIDE_TO_BOOK' AND status = N'Active';

    DECLARE @NewBookWorkflowId uniqueidentifier = NEWID();

    INSERT INTO dbo.WORKFLOW (id, name, description, type, code, status, create_at)
    VALUES (
        @NewBookWorkflowId,
        N'Tìm và hướng dẫn tới sách',
        N'Dẫn reader tới kệ của bản sách đã chọn và thông báo vị trí.',
        N'SYSTEM',
        N'SEARCH_AND_GUIDE_TO_BOOK',
        N'Active',
        SYSUTCDATETIME()
    );

    INSERT INTO dbo.WORKFLOW_STEP (id, workflow_id, sequence_no, step_type, name, description, configuration, created_at)
    VALUES
        (NEWID(), @NewBookWorkflowId, 1, N'NOTIFY', N'Thông báo bắt đầu dẫn đường', NULL,
            N'{"id":"1","type":"NOTIFY","name":"Thông báo bắt đầu dẫn đường","params":{"channel":"SPEAKER_TTS","content":"Mời bạn đi theo tôi."},"output_mapping":{},"transitions":{"on_success":"2","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewBookWorkflowId, 2, N'WAIT', N'Chờ đọc thông báo bắt đầu', NULL,
            N'{"id":"2","type":"WAIT","name":"Chờ đọc thông báo bắt đầu","params":{"duration_sec":2},"output_mapping":{},"transitions":{"on_success":"3","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewBookWorkflowId, 3, N'MOVE', N'Di chuyển đến kệ sách', NULL,
            N'{"id":"3","type":"MOVE","name":"Di chuyển đến kệ sách","params":{"target":"${endpoint}"},"output_mapping":{"move_status":"move_status","final_pose":"current_pose"},"transitions":{"on_success":"4","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewBookWorkflowId, 4, N'NOTIFY', N'Thông báo đã đến kệ sách', NULL,
            N'{"id":"4","type":"NOTIFY","name":"Thông báo đã đến kệ sách","params":{"channel":"SPEAKER_TTS","content":"Đã đến vị trí sách cần tìm."},"output_mapping":{},"transitions":{"on_success":"5","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewBookWorkflowId, 5, N'WAIT', N'Chờ đọc thông báo tới nơi', NULL,
            N'{"id":"5","type":"WAIT","name":"Chờ đọc thông báo tới nơi","params":{"duration_sec":4},"output_mapping":{},"transitions":{"on_success":"6","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewBookWorkflowId, 6, N'END', N'Kết thúc thành công', NULL,
            N'{"id":"6","type":"END","name":"Kết thúc thành công","params":{"result_status":"SUCCEEDED","message":"Đã dẫn đến vị trí sách."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewBookWorkflowId, 7, N'END', N'Kết thúc thất bại', NULL,
            N'{"id":"7","type":"END","name":"Kết thúc thất bại","params":{"result_status":"FAILED","message":"Không hoàn thành dẫn đường đến sách."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME());
END

IF EXISTS (
    SELECT 1
    FROM dbo.WORKFLOW w
    WHERE w.code = N'SEARCH_AND_GUIDE_TO_FACILITY'
      AND w.status = N'Active'
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.WORKFLOW_STEP s
          WHERE s.workflow_id = w.id
            AND s.sequence_no = 1
            AND s.step_type = N'NOTIFY'
      )
)
BEGIN
    UPDATE dbo.WORKFLOW
    SET status = N'Inactive'
    WHERE code = N'SEARCH_AND_GUIDE_TO_FACILITY' AND status = N'Active';

    DECLARE @NewFacilityWorkflowId uniqueidentifier = NEWID();

    INSERT INTO dbo.WORKFLOW (id, name, description, type, code, status, create_at)
    VALUES (
        @NewFacilityWorkflowId,
        N'Tìm và hướng dẫn tới khu vực',
        N'Dẫn người dùng tới khu vực thư viện đã chọn và thông báo khi đến nơi.',
        N'SYSTEM',
        N'SEARCH_AND_GUIDE_TO_FACILITY',
        N'Active',
        SYSUTCDATETIME()
    );

    INSERT INTO dbo.WORKFLOW_STEP (id, workflow_id, sequence_no, step_type, name, description, configuration, created_at)
    VALUES
        (NEWID(), @NewFacilityWorkflowId, 1, N'NOTIFY', N'Thông báo bắt đầu dẫn đường', NULL,
            N'{"id":"1","type":"NOTIFY","name":"Thông báo bắt đầu dẫn đường","params":{"channel":"SPEAKER_TTS","content":"Mời bạn đi theo tôi."},"output_mapping":{},"transitions":{"on_success":"2","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewFacilityWorkflowId, 2, N'WAIT', N'Chờ đọc thông báo bắt đầu', NULL,
            N'{"id":"2","type":"WAIT","name":"Chờ đọc thông báo bắt đầu","params":{"duration_sec":2},"output_mapping":{},"transitions":{"on_success":"3","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewFacilityWorkflowId, 3, N'MOVE', N'Di chuyển đến khu vực', NULL,
            N'{"id":"3","type":"MOVE","name":"Di chuyển đến khu vực","params":{"target":"${endpoint}"},"output_mapping":{"move_status":"move_status","final_pose":"current_pose"},"transitions":{"on_success":"4","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewFacilityWorkflowId, 4, N'NOTIFY', N'Thông báo đã đến khu vực', NULL,
            N'{"id":"4","type":"NOTIFY","name":"Thông báo đã đến khu vực","params":{"channel":"SPEAKER_TTS","content":"Đã đến khu vực cần tìm."},"output_mapping":{},"transitions":{"on_success":"5","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewFacilityWorkflowId, 5, N'WAIT', N'Chờ đọc thông báo tới nơi', NULL,
            N'{"id":"5","type":"WAIT","name":"Chờ đọc thông báo tới nơi","params":{"duration_sec":4},"output_mapping":{},"transitions":{"on_success":"6","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewFacilityWorkflowId, 6, N'END', N'Kết thúc thành công', NULL,
            N'{"id":"6","type":"END","name":"Kết thúc thành công","params":{"result_status":"SUCCEEDED","message":"Đã dẫn đến khu vực."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewFacilityWorkflowId, 7, N'END', N'Kết thúc thất bại', NULL,
            N'{"id":"7","type":"END","name":"Kết thúc thất bại","params":{"result_status":"FAILED","message":"Không hoàn thành dẫn đường đến khu vực."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME());
END
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore workflow definitions from backup to reverse this migration.");
}
