using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261218150000_P2_MultiRobotAndModels")]
[DbContext(typeof(LiBotDbContext))]
public sealed class P2_MultiRobotAndModels : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
-- 1. Create ROBOT_MODEL and seed default LIBBOT-M1
IF OBJECT_ID(N'dbo.ROBOT_MODEL', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ROBOT_MODEL (
        id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ROBOT_MODEL PRIMARY KEY,
        code NVARCHAR(100) NOT NULL,
        capabilities NVARCHAR(MAX) NOT NULL,
        default_params NVARCHAR(MAX) NOT NULL,
        is_active BIT NOT NULL CONSTRAINT DF_ROBOT_MODEL_is_active DEFAULT 1,
        created_at DATETIME2 NOT NULL,
        updated_at DATETIME2 NOT NULL
    );
    CREATE UNIQUE INDEX IX_ROBOT_MODEL_code ON dbo.ROBOT_MODEL (code);
END;

IF NOT EXISTS (SELECT 1 FROM dbo.ROBOT_MODEL WHERE code = N'LIBBOT-M1')
BEGIN
    INSERT INTO dbo.ROBOT_MODEL (id, code, capabilities, default_params, is_active, created_at, updated_at)
    VALUES (
        '11111111-1111-4111-8111-111111111101',
        N'LIBBOT-M1',
        N'{"hasCamera":true,"hasSpeaker":true,"hasAutoDock":true}',
        N'{"maxLinearSpeed":0.5,"maxAngularSpeed":1.0,"footprintRadius":0.3,"batteryLowPct":20,"telemetryHz":5,"bookDetectConfThreshold":0.5,"shelfClearanceM":0.4,"amclLocalizationTimeoutSec":20,"idleReturnParkSec":20}',
        1,
        SYSUTCDATETIME(),
        SYSUTCDATETIME()
    );
END;

IF COL_LENGTH(N'dbo.ROBOT', N'model_id') IS NULL
    ALTER TABLE dbo.ROBOT ADD model_id UNIQUEIDENTIFIER NULL;
""");

        migrationBuilder.Sql("""
-- 2. Backfill ROBOT.model_id, enforce NOT NULL + FK, add P2 columns, drop map_id & status
DECLARE @DefaultModelId UNIQUEIDENTIFIER = (SELECT TOP 1 id FROM dbo.ROBOT_MODEL WHERE code = N'LIBBOT-M1');

UPDATE dbo.ROBOT SET model_id = @DefaultModelId WHERE model_id IS NULL;

IF EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.ROBOT') AND name = N'model_id' AND is_nullable = 1
)
    ALTER TABLE dbo.ROBOT ALTER COLUMN model_id UNIQUEIDENTIFIER NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_ROBOT_ROBOT_MODEL_model_id')
    ALTER TABLE dbo.ROBOT ADD CONSTRAINT FK_ROBOT_ROBOT_MODEL_model_id
        FOREIGN KEY (model_id) REFERENCES dbo.ROBOT_MODEL (id) ON DELETE NO ACTION;

IF COL_LENGTH(N'dbo.ROBOT', N'provisioning_state') IS NULL
    ALTER TABLE dbo.ROBOT ADD provisioning_state NVARCHAR(32) NOT NULL CONSTRAINT DF_ROBOT_provisioning_state DEFAULT N'REGISTERED';

IF COL_LENGTH(N'dbo.ROBOT', N'param_overrides') IS NULL
    ALTER TABLE dbo.ROBOT ADD param_overrides NVARCHAR(MAX) NULL;

IF COL_LENGTH(N'dbo.ROBOT', N'desired_active_map_id') IS NULL
    ALTER TABLE dbo.ROBOT ADD desired_active_map_id UNIQUEIDENTIFIER NULL;

IF COL_LENGTH(N'dbo.ROBOT', N'reported_active_map_id') IS NULL
    ALTER TABLE dbo.ROBOT ADD reported_active_map_id UNIQUEIDENTIFIER NULL;

IF COL_LENGTH(N'dbo.ROBOT', N'localization_state') IS NULL
    ALTER TABLE dbo.ROBOT ADD localization_state NVARCHAR(32) NOT NULL CONSTRAINT DF_ROBOT_localization_state DEFAULT N'UNLOCALIZED';

IF COL_LENGTH(N'dbo.ROBOT', N'connection_state') IS NULL
    ALTER TABLE dbo.ROBOT ADD connection_state NVARCHAR(16) NOT NULL CONSTRAINT DF_ROBOT_connection_state DEFAULT N'OFFLINE';

IF COL_LENGTH(N'dbo.ROBOT', N'last_seen_at') IS NULL
    ALTER TABLE dbo.ROBOT ADD last_seen_at DATETIME2 NULL;

-- Backfill desired_active_map_id from legacy map_id before dropping map_id
IF COL_LENGTH(N'dbo.ROBOT', N'map_id') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        UPDATE dbo.ROBOT
        SET desired_active_map_id = map_id
        WHERE desired_active_map_id IS NULL AND map_id IS NOT NULL;
    ';
END;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_ROBOT_MAP_desired_active_map_id')
    ALTER TABLE dbo.ROBOT ADD CONSTRAINT FK_ROBOT_MAP_desired_active_map_id
        FOREIGN KEY (desired_active_map_id) REFERENCES dbo.MAP (id) ON DELETE NO ACTION;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_ROBOT_MAP_reported_active_map_id')
    ALTER TABLE dbo.ROBOT ADD CONSTRAINT FK_ROBOT_MAP_reported_active_map_id
        FOREIGN KEY (reported_active_map_id) REFERENCES dbo.MAP (id) ON DELETE NO ACTION;

-- Drop legacy FKs/indexes/constraints/columns for map_id and status on ROBOT
DECLARE @fkName sysname, @dropSql nvarchar(max);
DECLARE fk_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT fk.name
    FROM sys.foreign_keys fk
    JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
    JOIN sys.columns c ON fkc.parent_object_id = c.object_id AND fkc.parent_column_id = c.column_id
    WHERE fk.parent_object_id = OBJECT_ID(N'dbo.ROBOT') AND c.name IN (N'map_id', N'status');
OPEN fk_cur;
FETCH NEXT FROM fk_cur INTO @fkName;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @dropSql = N'ALTER TABLE dbo.ROBOT DROP CONSTRAINT ' + QUOTENAME(@fkName);
    EXEC sys.sp_executesql @dropSql;
    FETCH NEXT FROM fk_cur INTO @fkName;
END;
CLOSE fk_cur;
DEALLOCATE fk_cur;

DECLARE @idxName sysname;
DECLARE idx_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT i.name
    FROM sys.indexes i
    JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
    JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
    WHERE i.object_id = OBJECT_ID(N'dbo.ROBOT') AND c.name IN (N'map_id', N'status') AND i.is_primary_key = 0;
OPEN idx_cur;
FETCH NEXT FROM idx_cur INTO @idxName;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @dropSql = N'DROP INDEX ' + QUOTENAME(@idxName) + N' ON dbo.ROBOT';
    EXEC sys.sp_executesql @dropSql;
    FETCH NEXT FROM idx_cur INTO @idxName;
END;
CLOSE idx_cur;
DEALLOCATE idx_cur;

DECLARE @dcName sysname;
DECLARE dc_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT dc.name
    FROM sys.default_constraints dc
    JOIN sys.columns c ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.ROBOT') AND c.name IN (N'map_id', N'status');
OPEN dc_cur;
FETCH NEXT FROM dc_cur INTO @dcName;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @dropSql = N'ALTER TABLE dbo.ROBOT DROP CONSTRAINT ' + QUOTENAME(@dcName);
    EXEC sys.sp_executesql @dropSql;
    FETCH NEXT FROM dc_cur INTO @dcName;
END;
CLOSE dc_cur;
DEALLOCATE dc_cur;

IF COL_LENGTH(N'dbo.ROBOT', N'map_id') IS NOT NULL
    ALTER TABLE dbo.ROBOT DROP COLUMN map_id;

IF COL_LENGTH(N'dbo.ROBOT', N'status') IS NOT NULL
    ALTER TABLE dbo.ROBOT DROP COLUMN status;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ROBOT') AND name = N'IX_ROBOT_serial_number')
    CREATE UNIQUE INDEX IX_ROBOT_serial_number ON dbo.ROBOT (serial_number);

-- 3. Create ROBOT_CREDENTIAL
IF OBJECT_ID(N'dbo.ROBOT_CREDENTIAL', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ROBOT_CREDENTIAL (
        id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ROBOT_CREDENTIAL PRIMARY KEY,
        robot_id UNIQUEIDENTIFIER NOT NULL,
        type NVARCHAR(50) NOT NULL,
        secret_hash NVARCHAR(255) NOT NULL,
        revoked_at DATETIME2 NULL,
        created_at DATETIME2 NOT NULL,
        CONSTRAINT FK_ROBOT_CREDENTIAL_ROBOT_robot_id FOREIGN KEY (robot_id) REFERENCES dbo.ROBOT (id) ON DELETE CASCADE
    );
    CREATE INDEX IX_ROBOT_CREDENTIAL_robot_id ON dbo.ROBOT_CREDENTIAL (robot_id);
END;

-- 4. Drop CONFIG_BATTERY_ROBOT
IF OBJECT_ID(N'dbo.CONFIG_BATTERY_ROBOT', N'U') IS NOT NULL
    DROP TABLE dbo.CONFIG_BATTERY_ROBOT;

-- 5. Deduplicate WORKFLOW by code (including BOOKSHELF_INVENTORY) and add filtered UNIQUE(code)
;WITH RankedWorkflows AS (
    SELECT
        id,
        code,
        ROW_NUMBER() OVER (
            PARTITION BY code
            ORDER BY CASE WHEN status = N'Active' THEN 0 ELSE 1 END, create_at DESC, id DESC
        ) AS rn,
        FIRST_VALUE(id) OVER (
            PARTITION BY code
            ORDER BY CASE WHEN status = N'Active' THEN 0 ELSE 1 END, create_at DESC, id DESC
        ) AS keep_id
    FROM dbo.WORKFLOW
    WHERE code IS NOT NULL
)
SELECT id AS dup_id, keep_id
INTO #WorkflowDuplicates
FROM RankedWorkflows
WHERE rn > 1;

IF EXISTS (SELECT 1 FROM #WorkflowDuplicates)
BEGIN
    UPDATE j SET workflow_id = d.keep_id
    FROM dbo.JOB j
    JOIN #WorkflowDuplicates d ON j.workflow_id = d.dup_id;

    UPDATE s SET workflow_id = d.keep_id
    FROM dbo.SCHEDULE s
    JOIN #WorkflowDuplicates d ON s.workflow_id = d.dup_id;

    -- Re-map JOB_STEP references from duplicate workflow steps if any, or delete orphan steps of duplicate workflows
    DELETE js
    FROM dbo.JOB_STEP js
    JOIN dbo.WORKFLOW_STEP ws ON js.workflow_step_id = ws.id
    JOIN #WorkflowDuplicates d ON ws.workflow_id = d.dup_id
    WHERE NOT EXISTS (SELECT 1 FROM dbo.JOB_EVENT je WHERE je.job_step_id = js.id);

    DELETE ws
    FROM dbo.WORKFLOW_STEP ws
    JOIN #WorkflowDuplicates d ON ws.workflow_id = d.dup_id
    WHERE NOT EXISTS (SELECT 1 FROM dbo.JOB_STEP js WHERE js.workflow_step_id = ws.id);

    DELETE w
    FROM dbo.WORKFLOW w
    JOIN #WorkflowDuplicates d ON w.id = d.dup_id
    WHERE NOT EXISTS (SELECT 1 FROM dbo.WORKFLOW_STEP ws WHERE ws.workflow_id = w.id);

    -- If any duplicate still has historical JOB_STEP rows, clear its code so UNIQUE(code) succeeds without losing history
    UPDATE w SET code = NULL
    FROM dbo.WORKFLOW w
    JOIN #WorkflowDuplicates d ON w.id = d.dup_id;
END;

DROP TABLE #WorkflowDuplicates;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.WORKFLOW') AND name = N'IX_WORKFLOW_code')
    CREATE UNIQUE INDEX IX_WORKFLOW_code ON dbo.WORKFLOW (code) WHERE [code] IS NOT NULL;
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("P2_MultiRobotAndModels cannot be reverted automatically; restore database backup.");
}
