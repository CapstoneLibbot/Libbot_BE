using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261204000000_AddAuthSessions")]
[DbContext(typeof(LiBotDbContext))]
public sealed class AddAuthSessions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF OBJECT_ID(N'dbo.AUTH_SESSION', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AUTH_SESSION
    (
        [id] uniqueidentifier NOT NULL,
        [account_id] uniqueidentifier NOT NULL,
        [created_at] datetime2(7) NOT NULL,
        [expires_at] datetime2(7) NOT NULL,
        [revoked_at] datetime2(7) NULL,
        CONSTRAINT [PK_AUTH_SESSION] PRIMARY KEY ([id]),
        CONSTRAINT [FK_AUTH_SESSION_ACCOUNT] FOREIGN KEY ([account_id])
            REFERENCES dbo.ACCOUNT ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AUTH_SESSION_ACCOUNT_ID'
    AND object_id = OBJECT_ID(N'dbo.AUTH_SESSION'))
    CREATE INDEX [IX_AUTH_SESSION_ACCOUNT_ID] ON dbo.AUTH_SESSION ([account_id]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AUTH_SESSION_EXPIRES_AT'
    AND object_id = OBJECT_ID(N'dbo.AUTH_SESSION'))
    CREATE INDEX [IX_AUTH_SESSION_EXPIRES_AT] ON dbo.AUTH_SESSION ([expires_at]);
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("IF OBJECT_ID(N'dbo.AUTH_SESSION', N'U') IS NOT NULL DROP TABLE dbo.AUTH_SESSION;");
}
