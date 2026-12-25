using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261225093000_RemoveHasSpeakerCapability")]
[DbContext(typeof(LiBotDbContext))]
public sealed class RemoveHasSpeakerCapability : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
UPDATE dbo.ROBOT_MODEL
SET capabilities = JSON_MODIFY(JSON_MODIFY(capabilities, '$.has_speaker', NULL), '$.hasSpeaker', NULL),
    updated_at = SYSUTCDATETIME()
WHERE ISJSON(capabilities) = 1
  AND (JSON_VALUE(capabilities, '$.has_speaker') IS NOT NULL OR JSON_VALUE(capabilities, '$.hasSpeaker') IS NOT NULL);
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
UPDATE dbo.ROBOT_MODEL
SET capabilities = JSON_MODIFY(capabilities, '$.has_speaker', CAST(1 AS BIT)),
    updated_at = SYSUTCDATETIME()
WHERE ISJSON(capabilities) = 1
  AND JSON_VALUE(capabilities, '$.has_speaker') IS NULL;
""");
    }
}
