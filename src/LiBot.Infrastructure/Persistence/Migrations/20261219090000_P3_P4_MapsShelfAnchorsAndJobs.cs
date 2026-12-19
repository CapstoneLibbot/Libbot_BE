using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261219090000_P3_P4_MapsShelfAnchorsAndJobs")]
[DbContext(typeof(LiBotDbContext))]
public sealed class P3_P4_MapsShelfAnchorsAndJobs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
-- 1. Create SHELF_ANCHOR and backfill from SHELF.start_endpoint_id / end_endpoint_id
IF OBJECT_ID(N'dbo.SHELF_ANCHOR', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SHELF_ANCHOR (
        id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_SHELF_ANCHOR PRIMARY KEY,
        shelf_id UNIQUEIDENTIFIER NOT NULL,
        map_id UNIQUEIDENTIFIER NOT NULL,
        start_endpoint_id UNIQUEIDENTIFIER NOT NULL,
        end_endpoint_id UNIQUEIDENTIFIER NOT NULL,
        CONSTRAINT FK_SHELF_ANCHOR_SHELF_shelf_id FOREIGN KEY (shelf_id) REFERENCES dbo.SHELF (id),
        CONSTRAINT FK_SHELF_ANCHOR_MAP_map_id FOREIGN KEY (map_id) REFERENCES dbo.MAP (id),
        CONSTRAINT FK_SHELF_ANCHOR_ENDPOINT_start_endpoint_id FOREIGN KEY (start_endpoint_id) REFERENCES dbo.ENDPOINT (id),
        CONSTRAINT FK_SHELF_ANCHOR_ENDPOINT_end_endpoint_id FOREIGN KEY (end_endpoint_id) REFERENCES dbo.ENDPOINT (id)
    );
    CREATE UNIQUE INDEX IX_SHELF_ANCHOR_shelf_id_map_id ON dbo.SHELF_ANCHOR (shelf_id, map_id);
END;

IF COL_LENGTH(N'dbo.SHELF', N'start_endpoint_id') IS NOT NULL
AND COL_LENGTH(N'dbo.SHELF', N'end_endpoint_id') IS NOT NULL
BEGIN
    INSERT INTO dbo.SHELF_ANCHOR (id, shelf_id, map_id, start_endpoint_id, end_endpoint_id)
    SELECT
        NEWID(),
        s.id,
        e.map_id,
        s.start_endpoint_id,
        s.end_endpoint_id
    FROM dbo.SHELF s
    INNER JOIN dbo.ENDPOINT e ON e.id = s.start_endpoint_id
    WHERE s.start_endpoint_id IS NOT NULL
      AND s.end_endpoint_id IS NOT NULL
      AND NOT EXISTS (
          SELECT 1 FROM dbo.SHELF_ANCHOR sa
          WHERE sa.shelf_id = s.id AND sa.map_id = e.map_id
      );

    DECLARE @dropShelfFkSql NVARCHAR(MAX) = N'';
    SELECT @dropShelfFkSql += N'ALTER TABLE dbo.SHELF DROP CONSTRAINT ' + QUOTENAME(fk.name) + N';'
    FROM sys.foreign_keys fk
    INNER JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
    INNER JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
    WHERE fk.parent_object_id = OBJECT_ID(N'dbo.SHELF')
      AND c.name IN (N'start_endpoint_id', N'end_endpoint_id');
    IF LEN(@dropShelfFkSql) > 0 EXEC sp_executesql @dropShelfFkSql;

    DECLARE @dropShelfIxSql NVARCHAR(MAX) = N'';
    SELECT @dropShelfIxSql += N'DROP INDEX ' + QUOTENAME(i.name) + N' ON dbo.SHELF;'
    FROM sys.indexes i
    INNER JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
    INNER JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
    WHERE i.object_id = OBJECT_ID(N'dbo.SHELF')
      AND c.name IN (N'start_endpoint_id', N'end_endpoint_id')
      AND i.is_primary_key = 0;
    IF LEN(@dropShelfIxSql) > 0 EXEC sp_executesql @dropShelfIxSql;

    IF COL_LENGTH(N'dbo.SHELF', N'start_endpoint_id') IS NOT NULL
        ALTER TABLE dbo.SHELF DROP COLUMN start_endpoint_id;
    IF COL_LENGTH(N'dbo.SHELF', N'end_endpoint_id') IS NOT NULL
        ALTER TABLE dbo.SHELF DROP COLUMN end_endpoint_id;
END;
""");

        migrationBuilder.Sql("""
-- 2. Update MAP table (P3a + P4)
IF COL_LENGTH(N'dbo.MAP', N'source_robot_id') IS NULL
    ALTER TABLE dbo.MAP ADD source_robot_id UNIQUEIDENTIFIER NULL;
IF COL_LENGTH(N'dbo.MAP', N'resolution') IS NULL
    ALTER TABLE dbo.MAP ADD resolution FLOAT NULL;
IF COL_LENGTH(N'dbo.MAP', N'origin_x') IS NULL
    ALTER TABLE dbo.MAP ADD origin_x FLOAT NULL;
IF COL_LENGTH(N'dbo.MAP', N'origin_y') IS NULL
    ALTER TABLE dbo.MAP ADD origin_y FLOAT NULL;
IF COL_LENGTH(N'dbo.MAP', N'origin_yaw') IS NULL
    ALTER TABLE dbo.MAP ADD origin_yaw FLOAT NULL;
IF COL_LENGTH(N'dbo.MAP', N'storage_path_pgm') IS NULL
    ALTER TABLE dbo.MAP ADD storage_path_pgm NVARCHAR(500) NULL;
IF COL_LENGTH(N'dbo.MAP', N'storage_path_yaml') IS NULL
    ALTER TABLE dbo.MAP ADD storage_path_yaml NVARCHAR(500) NULL;
IF COL_LENGTH(N'dbo.MAP', N'storage_path_preview') IS NULL
    ALTER TABLE dbo.MAP ADD storage_path_preview NVARCHAR(500) NULL;
IF COL_LENGTH(N'dbo.MAP', N'checksum_sha256') IS NULL
    ALTER TABLE dbo.MAP ADD checksum_sha256 VARCHAR(64) NULL;
IF COL_LENGTH(N'dbo.MAP', N'zones_checksum') IS NULL
    ALTER TABLE dbo.MAP ADD zones_checksum VARCHAR(64) NULL;
IF COL_LENGTH(N'dbo.MAP', N'created_at') IS NULL
    ALTER TABLE dbo.MAP ADD created_at DATETIME2 NOT NULL CONSTRAINT DF_MAP_created_at DEFAULT SYSUTCDATETIME();

IF OBJECT_ID(N'FK_MAP_ROBOT_source_robot_id', N'F') IS NULL
    ALTER TABLE dbo.MAP ADD CONSTRAINT FK_MAP_ROBOT_source_robot_id
        FOREIGN KEY (source_robot_id) REFERENCES dbo.ROBOT (id);

IF EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.MAP') AND name = N'width' AND is_nullable = 0
)
    ALTER TABLE dbo.MAP ALTER COLUMN width INT NULL;

IF EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.MAP') AND name = N'height' AND is_nullable = 0
)
    ALTER TABLE dbo.MAP ALTER COLUMN height INT NULL;

UPDATE dbo.MAP SET status = N'READY' WHERE status = N'Active';
UPDATE dbo.MAP SET status = N'ARCHIVED' WHERE status = N'Archived';

IF COL_LENGTH(N'dbo.MAP', N'map_data') IS NOT NULL
    ALTER TABLE dbo.MAP DROP COLUMN map_data;
IF COL_LENGTH(N'dbo.MAP', N'version') IS NOT NULL
    ALTER TABLE dbo.MAP DROP COLUMN version;
""");

        migrationBuilder.Sql("""
-- 3. Add JOB.map_id (P3b)
IF COL_LENGTH(N'dbo.JOB', N'map_id') IS NULL
    ALTER TABLE dbo.JOB ADD map_id UNIQUEIDENTIFIER NULL;

IF OBJECT_ID(N'FK_JOB_MAP_map_id', N'F') IS NULL
    ALTER TABLE dbo.JOB ADD CONSTRAINT FK_JOB_MAP_map_id
        FOREIGN KEY (map_id) REFERENCES dbo.MAP (id);
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Forward-only schema evolution for P3/P4.
    }
}
