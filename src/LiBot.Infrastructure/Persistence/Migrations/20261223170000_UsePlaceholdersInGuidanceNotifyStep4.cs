using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261223170000_UsePlaceholdersInGuidanceNotifyStep4")]
[DbContext(typeof(LiBotDbContext))]
public sealed class UsePlaceholdersInGuidanceNotifyStep4 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
UPDATE s
SET s.configuration = N'{"id":"4","type":"NOTIFY","name":"Thông báo đã đến kệ sách","params":{"channel":"SPEAKER_TTS","content":"Đã đến vị trí sách {BookTitle}, sách nằm ở {ShelfName}, ngăn {LevelNumber}."},"output_mapping":{},"transitions":{"on_success":"5","on_error":"7"},"policy":{}}'
FROM dbo.WORKFLOW_STEP s
INNER JOIN dbo.WORKFLOW w ON w.id = s.workflow_id
WHERE w.code = N'SEARCH_AND_GUIDE_TO_BOOK'
  AND w.status = N'Active'
  AND s.sequence_no = 4
  AND s.step_type = N'NOTIFY'
  AND (
      JSON_VALUE(s.configuration, '$.params.content') = N'Đã đến vị trí sách cần tìm.'
      OR JSON_VALUE(s.configuration, '$.params.content') IS NULL
  );

UPDATE s
SET s.configuration = N'{"id":"4","type":"NOTIFY","name":"Thông báo đã đến khu vực","params":{"channel":"SPEAKER_TTS","content":"Đã đến {FacilityName}."},"output_mapping":{},"transitions":{"on_success":"5","on_error":"7"},"policy":{}}'
FROM dbo.WORKFLOW_STEP s
INNER JOIN dbo.WORKFLOW w ON w.id = s.workflow_id
WHERE w.code = N'SEARCH_AND_GUIDE_TO_FACILITY'
  AND w.status = N'Active'
  AND s.sequence_no = 4
  AND s.step_type = N'NOTIFY'
  AND (
      JSON_VALUE(s.configuration, '$.params.content') = N'Đã đến khu vực cần tìm.'
      OR JSON_VALUE(s.configuration, '$.params.content') IS NULL
  );
""");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore workflow definitions from backup to reverse this migration.");
}
