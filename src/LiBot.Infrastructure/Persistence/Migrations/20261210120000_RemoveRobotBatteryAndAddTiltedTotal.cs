using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261210120000_RemoveRobotBatteryAndAddTiltedTotal")]
[DbContext(typeof(LiBotDbContext))]
public sealed class RemoveRobotBatteryAndAddTiltedTotal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "battery_level", table: "ROBOT");
        migrationBuilder.DropColumn(name: "current_battery_level", table: "ROBOT_LOG");
        migrationBuilder.AddColumn<int>(name: "total_tilted", table: "INVENTORY_REPORT", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<int>(name: "status", table: "INVENTORY_REPORT", nullable: false, defaultValue: 1);
        migrationBuilder.RenameColumn(name: "scope_type", table: "INVENTORY_REPORT", newName: "scope_context");
        migrationBuilder.AddColumn<string>(name: "scope_context", table: "JOB", nullable: true);
        migrationBuilder.AddColumn<string>(name: "execution_mode", table: "JOB", maxLength: 16, nullable: false, defaultValue: "real");
        migrationBuilder.AddColumn<Guid>(name: "job_id", table: "JOB_STEP", nullable: true);
        migrationBuilder.Sql("UPDATE s SET job_id = t.job_id FROM dbo.JOB_STEP s INNER JOIN dbo.JOB_TASK t ON t.id = s.job_task_id");
        migrationBuilder.AlterColumn<Guid>(name: "job_id", table: "JOB_STEP", nullable: false, oldClrType: typeof(Guid), oldNullable: true);
        migrationBuilder.CreateIndex(name: "IX_JOB_STEP_job_id", table: "JOB_STEP", column: "job_id");
        migrationBuilder.AddForeignKey(name: "FK_JOB_STEP_JOB_job_id", table: "JOB_STEP", column: "job_id", principalTable: "JOB", principalColumn: "Id");
        migrationBuilder.AddColumn<Guid>(name: "workflow_id", table: "TASK_STEP", nullable: true);
        migrationBuilder.AddColumn<string>(name: "name", table: "TASK_STEP", nullable: true);
        migrationBuilder.Sql("UPDATE s SET workflow_id = t.workflow_id, name = t.name FROM dbo.TASK_STEP s INNER JOIN dbo.WORKFLOW_TASK t ON t.id = s.workflow_task_id");
        migrationBuilder.Sql("WITH ordered AS (SELECT s.id, ROW_NUMBER() OVER (PARTITION BY t.workflow_id ORDER BY t.sequence_no, s.sequence_no, s.id) AS n FROM dbo.TASK_STEP s INNER JOIN dbo.WORKFLOW_TASK t ON t.id = s.workflow_task_id) UPDATE s SET sequence_no = o.n FROM dbo.TASK_STEP s INNER JOIN ordered o ON o.id = s.id");
        migrationBuilder.AlterColumn<Guid>(name: "workflow_id", table: "TASK_STEP", nullable: false, oldClrType: typeof(Guid), oldNullable: true);
        migrationBuilder.AlterColumn<string>(name: "name", table: "TASK_STEP", nullable: false, oldClrType: typeof(string), oldNullable: true);
        migrationBuilder.CreateIndex(name: "IX_TASK_STEP_workflow_id", table: "TASK_STEP", column: "workflow_id");
        migrationBuilder.AddForeignKey(name: "FK_TASK_STEP_WORKFLOW_workflow_id", table: "TASK_STEP", column: "workflow_id", principalTable: "WORKFLOW", principalColumn: "Id");
        migrationBuilder.RenameTable(name: "TASK_STEP", newName: "WORKFLOW_STEP");
        migrationBuilder.RenameColumn(name: "task_step_id", table: "JOB_STEP", newName: "workflow_step_id");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(name: "workflow_step_id", table: "JOB_STEP", newName: "task_step_id");
        migrationBuilder.RenameTable(name: "WORKFLOW_STEP", newName: "TASK_STEP");
        migrationBuilder.DropForeignKey(name: "FK_TASK_STEP_WORKFLOW_workflow_id", table: "TASK_STEP");
        migrationBuilder.DropIndex(name: "IX_TASK_STEP_workflow_id", table: "TASK_STEP");
        migrationBuilder.DropColumn(name: "name", table: "TASK_STEP");
        migrationBuilder.DropColumn(name: "workflow_id", table: "TASK_STEP");
        migrationBuilder.DropForeignKey(name: "FK_JOB_STEP_JOB_job_id", table: "JOB_STEP");
        migrationBuilder.DropIndex(name: "IX_JOB_STEP_job_id", table: "JOB_STEP");
        migrationBuilder.DropColumn(name: "job_id", table: "JOB_STEP");
        migrationBuilder.DropColumn(name: "scope_context", table: "JOB");
        migrationBuilder.DropColumn(name: "execution_mode", table: "JOB");
        migrationBuilder.RenameColumn(name: "scope_context", table: "INVENTORY_REPORT", newName: "scope_type");
        migrationBuilder.DropColumn(name: "status", table: "INVENTORY_REPORT");
        migrationBuilder.DropColumn(name: "total_tilted", table: "INVENTORY_REPORT");
        migrationBuilder.AddColumn<double>(name: "battery_level", table: "ROBOT", nullable: false, defaultValue: 0d);
        migrationBuilder.AddColumn<double>(name: "current_battery_level", table: "ROBOT_LOG", nullable: false, defaultValue: 0d);
    }
}
