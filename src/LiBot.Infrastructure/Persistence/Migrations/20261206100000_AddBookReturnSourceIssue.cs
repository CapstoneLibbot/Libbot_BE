using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261206100000_AddBookReturnSourceIssue")]
[DbContext(typeof(LiBotDbContext))]
public sealed class AddBookReturnSourceIssue : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
IF COL_LENGTH(N'dbo.BOOK_ISSUE', N'related_issue_id') IS NULL
    ALTER TABLE dbo.BOOK_ISSUE ADD [related_issue_id] uniqueidentifier NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.BOOK_ISSUE') AND name = N'IX_BOOK_ISSUE_related_issue_id')
    CREATE INDEX [IX_BOOK_ISSUE_related_issue_id] ON dbo.BOOK_ISSUE([related_issue_id]);

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.BOOK_ISSUE') AND name = N'FK_BOOK_ISSUE_BOOK_ISSUE_related_issue_id')
    ALTER TABLE dbo.BOOK_ISSUE ADD CONSTRAINT [FK_BOOK_ISSUE_BOOK_ISSUE_related_issue_id]
        FOREIGN KEY ([related_issue_id]) REFERENCES dbo.BOOK_ISSUE([Id]) ON DELETE NO ACTION;
""");

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.BOOK_ISSUE') AND name = N'FK_BOOK_ISSUE_BOOK_ISSUE_related_issue_id')
    ALTER TABLE dbo.BOOK_ISSUE DROP CONSTRAINT [FK_BOOK_ISSUE_BOOK_ISSUE_related_issue_id];
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.BOOK_ISSUE') AND name = N'IX_BOOK_ISSUE_related_issue_id')
    DROP INDEX [IX_BOOK_ISSUE_related_issue_id] ON dbo.BOOK_ISSUE;
IF COL_LENGTH(N'dbo.BOOK_ISSUE', N'related_issue_id') IS NOT NULL
    ALTER TABLE dbo.BOOK_ISSUE DROP COLUMN [related_issue_id];
""");
}
