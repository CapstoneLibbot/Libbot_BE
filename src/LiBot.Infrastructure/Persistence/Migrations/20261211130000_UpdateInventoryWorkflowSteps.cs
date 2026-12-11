using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261211130000_UpdateInventoryWorkflowSteps")]
[DbContext(typeof(LiBotDbContext))]
public sealed class UpdateInventoryWorkflowSteps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
IF EXISTS (
    SELECT 1
    FROM dbo.WORKFLOW w
    WHERE w.code = N'BOOKSHELF_INVENTORY'
      AND w.status = N'Active'
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.WORKFLOW_STEP s
          WHERE s.workflow_id = w.id
            AND s.sequence_no = 1
            AND s.step_type = N'PROCESS_DATA'
            AND ISJSON(s.configuration) = 1
            AND JSON_VALUE(s.configuration, '$.output_mapping."data.selected_shelf"') = N'selected_shelf'
      )
)
BEGIN
    UPDATE dbo.WORKFLOW
    SET status = N'Inactive'
    WHERE code = N'BOOKSHELF_INVENTORY' AND status = N'Active';

    DECLARE @NewWorkflowId uniqueidentifier = NEWID();

    INSERT INTO dbo.WORKFLOW (id, name, description, type, code, status, create_at)
    VALUES (
        @NewWorkflowId,
        N'Kiểm kê kệ sách',
        N'Quét và đối soát các kệ đã chọn.',
        N'SYSTEM',
        N'BOOKSHELF_INVENTORY',
        N'Active',
        SYSUTCDATETIME()
    );

    INSERT INTO dbo.WORKFLOW_STEP (id, workflow_id, sequence_no, step_type, name, description, configuration, created_at)
    VALUES
        (NEWID(), @NewWorkflowId, 1, N'PROCESS_DATA', N'ADVANCE_INVENTORY_SHELF', NULL,
            N'{"id":"1","type":"PROCESS_DATA","name":"ADVANCE_INVENTORY_SHELF","params":{"action":"ADVANCE_INVENTORY_SCOPE","payload":{"shelves":[]}},"output_mapping":{"data.selected_shelf":"selected_shelf","data.has_next":"has_next"},"transitions":{"on_success":"2","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 2, N'EVALUATE', N'CHECK_INVENTORY_SHELF', NULL,
            N'{"id":"2","type":"EVALUATE","name":"CHECK_INVENTORY_SHELF","params":{"left":"${has_next}","operator":"EQUAL","right":true},"output_mapping":{},"transitions":{"on_true":"3","on_false":"6","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 3, N'MOVE', N'MOVE_TO_INVENTORY_SHELF', NULL,
            N'{"id":"3","type":"MOVE","name":"MOVE_TO_INVENTORY_SHELF","params":{"target":"${selected_shelf.start_endpoint}"},"output_mapping":{"move_status":"move_status","final_pose":"current_pose"},"transitions":{"on_success":"4","on_error":"7","on_timeout":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 4, N'SCAN', N'Quét sách trên kệ', NULL,
            N'{"id":"4","type":"SCAN","name":"Quét sách trên kệ","params":{},"output_mapping":{"scanned_items":"scanned_items"},"transitions":{"on_success":"5","on_error":"7","on_timeout":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 5, N'PROCESS_DATA', N'VERIFY_SCANNED_BOOKS', NULL,
            N'{"id":"5","type":"PROCESS_DATA","name":"VERIFY_SCANNED_BOOKS","params":{"action":"VERIFY_BOOK","payload":{"shelf_id":"${selected_shelf.shelf_id}","scanned_items":"${scanned_items}"},"timeout_sec":10},"output_mapping":{},"transitions":{"on_success":"1","on_error":"7"},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 6, N'END', N'INVENTORY_SUCCEEDED', NULL,
            N'{"id":"6","type":"END","name":"INVENTORY_SUCCEEDED","params":{"result_status":"SUCCEEDED","message":"Kiểm kê hoàn tất."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME()),
        (NEWID(), @NewWorkflowId, 7, N'END', N'INVENTORY_FAILED', NULL,
            N'{"id":"7","type":"END","name":"INVENTORY_FAILED","params":{"result_status":"FAILED","message":"Kiểm kê không hoàn tất."},"output_mapping":{},"transitions":{},"policy":{}}', SYSUTCDATETIME());
END
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore workflow definitions from backup to reverse this migration.");
}
