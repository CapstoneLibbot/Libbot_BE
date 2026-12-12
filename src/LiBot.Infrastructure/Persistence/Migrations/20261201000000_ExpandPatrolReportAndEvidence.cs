using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261201000000_ExpandPatrolReportAndEvidence")]
[DbContext(typeof(LiBotDbContext))]
public sealed class ExpandPatrolReportAndEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF OBJECT_ID(N'dbo.PATROL_REPORT', N'U') IS NULL
    THROW 51060, 'The PATROL_REPORT table is missing; apply the logical ERD migrations first.', 1;

IF COL_LENGTH(N'dbo.PATROL_REPORT', N'status') IS NULL
    ALTER TABLE dbo.PATROL_REPORT ADD status nvarchar(16) NOT NULL
        CONSTRAINT df_patrol_report_status DEFAULT N'COMPLETED';
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("THROW 51061, 'Restore the database backup to reverse patrol report and evidence schema changes.', 1;");
}
