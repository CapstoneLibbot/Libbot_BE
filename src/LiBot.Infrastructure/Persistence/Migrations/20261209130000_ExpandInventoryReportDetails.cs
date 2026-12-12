using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261209130000_ExpandInventoryReportDetails")]
[DbContext(typeof(LiBotDbContext))]
public sealed class ExpandInventoryReportDetails : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'report_id') IS NULL AND COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'ReportId') IS NOT NULL
    EXEC sys.sp_rename N'dbo.INVENTORY_REPORT_DETAIL.ReportId', N'report_id', N'COLUMN';
IF COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'book_item_id') IS NULL AND COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'BookItemId') IS NOT NULL
    EXEC sys.sp_rename N'dbo.INVENTORY_REPORT_DETAIL.BookItemId', N'book_item_id', N'COLUMN';
IF COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'expected_shelf_level_id') IS NULL AND COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'ExpectedShelfLevelId') IS NOT NULL
    EXEC sys.sp_rename N'dbo.INVENTORY_REPORT_DETAIL.ExpectedShelfLevelId', N'expected_shelf_level_id', N'COLUMN';
IF COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'detected_shelf_level_id') IS NULL AND COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'DetectedShelfLevelId') IS NOT NULL
    EXEC sys.sp_rename N'dbo.INVENTORY_REPORT_DETAIL.DetectedShelfLevelId', N'detected_shelf_level_id', N'COLUMN';
IF COL_LENGTH(N'dbo.INVENTORY_REPORT_DETAIL', N'qr_code') IS NULL
    ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ADD qr_code nvarchar(256) NULL;

DECLARE @fk sysname;
DECLARE @sql nvarchar(max);
DECLARE detail_fks CURSOR LOCAL FAST_FORWARD FOR
    SELECT DISTINCT fk.name
    FROM sys.foreign_keys fk
    INNER JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
    INNER JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
    WHERE fk.parent_object_id = OBJECT_ID(N'dbo.INVENTORY_REPORT_DETAIL')
      AND c.name IN (N'book_item_id', N'detected_shelf_level_id');
OPEN detail_fks;
FETCH NEXT FROM detail_fks INTO @fk;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'ALTER TABLE dbo.INVENTORY_REPORT_DETAIL DROP CONSTRAINT ' + QUOTENAME(@fk);
    EXEC sys.sp_executesql @sql;
    FETCH NEXT FROM detail_fks INTO @fk;
END;
CLOSE detail_fks;
DEALLOCATE detail_fks;

ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ALTER COLUMN book_item_id uniqueidentifier NULL;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ALTER COLUMN detected_shelf_level_id uniqueidentifier NULL;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ADD CONSTRAINT fk_inventory_report_detail_book_item_id
    FOREIGN KEY (book_item_id) REFERENCES dbo.BOOK_ITEM(id) ON DELETE NO ACTION;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ADD CONSTRAINT fk_inventory_report_detail_detected_shelf_level_id
    FOREIGN KEY (detected_shelf_level_id) REFERENCES dbo.SHELF_LEVEL(id) ON DELETE NO ACTION;
EXEC sys.sp_executesql N'
    UPDATE detail
    SET qr_code = item.barcode
    FROM dbo.INVENTORY_REPORT_DETAIL detail
    INNER JOIN dbo.BOOK_ITEM item ON item.id = detail.book_item_id
    WHERE detail.qr_code IS NULL;';
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
DELETE FROM dbo.INVENTORY_REPORT_DETAIL WHERE book_item_id IS NULL OR detected_shelf_level_id IS NULL;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL DROP CONSTRAINT fk_inventory_report_detail_book_item_id;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL DROP CONSTRAINT fk_inventory_report_detail_detected_shelf_level_id;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ALTER COLUMN book_item_id uniqueidentifier NOT NULL;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ALTER COLUMN detected_shelf_level_id uniqueidentifier NOT NULL;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ADD CONSTRAINT FK_INVENTORY_REPORT_DETAIL_BOOK_ITEM_BookItemId
    FOREIGN KEY (book_item_id) REFERENCES dbo.BOOK_ITEM(id) ON DELETE NO ACTION;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL ADD CONSTRAINT FK_INVENTORY_REPORT_DETAIL_SHELF_LEVEL_DetectedShelfLevelId
    FOREIGN KEY (detected_shelf_level_id) REFERENCES dbo.SHELF_LEVEL(id) ON DELETE NO ACTION;
ALTER TABLE dbo.INVENTORY_REPORT_DETAIL DROP COLUMN qr_code;
""");
    }
}
