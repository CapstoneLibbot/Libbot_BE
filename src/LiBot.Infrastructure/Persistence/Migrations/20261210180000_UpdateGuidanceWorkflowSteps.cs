using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210180000_UpdateGuidanceWorkflowSteps")]
[DbContext(typeof(LiBotDbContext))]
public sealed class UpdateGuidanceWorkflowSteps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
IF EXISTS (
    SELECT w.id FROM dbo.WORKFLOW w
    LEFT JOIN dbo.WORKFLOW_STEP s ON s.workflow_id = w.id
    WHERE w.status = N'Active' AND w.code IN (N'SEARCH_AND_GUIDE_TO_BOOK', N'SEARCH_AND_GUIDE_TO_FACILITY')
    GROUP BY w.id
    HAVING COUNT(s.id) <> 4 OR SUM(CASE WHEN (s.sequence_no = 1 AND s.step_type = 'MOVE')
        OR (s.sequence_no = 2 AND s.step_type = 'NOTIFY') OR (s.sequence_no IN (3,4) AND s.step_type = 'END')
        THEN 1 ELSE 0 END) <> 4
) THROW 50000, 'Active guidance workflows must contain MOVE, NOTIFY and two END steps.', 1;

UPDATE s SET configuration = CASE s.sequence_no
 WHEN 1 THEN N'{"id":"1","type":"MOVE","name":"Di chuyển đến đích","params":{"target":"${endpoint}"},"output_mapping":{"move_status":"move_status","final_pose":"current_pose"},"transitions":{"on_success":"2","on_error":"4"},"policy":{}}'
 WHEN 2 THEN CASE WHEN w.code = N'SEARCH_AND_GUIDE_TO_BOOK'
  THEN N'{"id":"2","type":"NOTIFY","name":"Thông báo","params":{"channel":"SPEAKER_TTS","content":"Đã đến vị trí sách cần tìm."},"output_mapping":{},"transitions":{"on_success":"3","on_error":"4"},"policy":{}}'
  ELSE N'{"id":"2","type":"NOTIFY","name":"Thông báo","params":{"channel":"SPEAKER_TTS","content":"Đã đến khu vực cần tìm."},"output_mapping":{},"transitions":{"on_success":"3","on_error":"4"},"policy":{}}' END
 WHEN 3 THEN CASE WHEN w.code = N'SEARCH_AND_GUIDE_TO_BOOK'
  THEN N'{"id":"3","type":"END","name":"Kết thúc thành công","params":{"result_status":"SUCCEEDED","message":"Đã dẫn đến vị trí sách."},"output_mapping":{},"transitions":{},"policy":{}}'
  ELSE N'{"id":"3","type":"END","name":"Kết thúc thành công","params":{"result_status":"SUCCEEDED","message":"Đã dẫn đến khu vực."},"output_mapping":{},"transitions":{},"policy":{}}' END
 WHEN 4 THEN CASE WHEN w.code = N'SEARCH_AND_GUIDE_TO_BOOK'
  THEN N'{"id":"4","type":"END","name":"Kết thúc thất bại","params":{"result_status":"FAILED","message":"Không hoàn thành dẫn đường đến sách."},"output_mapping":{},"transitions":{},"policy":{}}'
  ELSE N'{"id":"4","type":"END","name":"Kết thúc thất bại","params":{"result_status":"FAILED","message":"Không hoàn thành dẫn đường đến khu vực."},"output_mapping":{},"transitions":{},"policy":{}}' END
 END
FROM dbo.WORKFLOW_STEP s JOIN dbo.WORKFLOW w ON w.id = s.workflow_id
WHERE w.status = N'Active' AND w.code IN (N'SEARCH_AND_GUIDE_TO_BOOK', N'SEARCH_AND_GUIDE_TO_FACILITY');
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore workflow definitions from backup to reverse this migration.");
}
