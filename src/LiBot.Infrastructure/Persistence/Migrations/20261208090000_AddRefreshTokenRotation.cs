using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations;

[Migration("20261208090000_AddRefreshTokenRotation")]
[DbContext(typeof(LiBotDbContext))]
public sealed class AddRefreshTokenRotation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH(N'dbo.AUTH_SESSION', N'token_hash') IS NULL
    ALTER TABLE dbo.AUTH_SESSION ADD [token_hash] char(64) NULL;

""");

        migrationBuilder.Sql("""
IF EXISTS (
    SELECT 1
    FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.AUTH_SESSION')
        AND name = N'token_hash'
        AND is_nullable = 1)
BEGIN
    UPDATE dbo.AUTH_SESSION
        SET [token_hash] = LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', CONVERT(varbinary(16), NEWID())), 2))
        WHERE [token_hash] IS NULL;
    ALTER TABLE dbo.AUTH_SESSION ALTER COLUMN [token_hash] char(64) NOT NULL;
END;
""");

        migrationBuilder.Sql("""
IF COL_LENGTH(N'dbo.AUTH_SESSION', N'replaced_by_session_id') IS NULL
    ALTER TABLE dbo.AUTH_SESSION ADD [replaced_by_session_id] uniqueidentifier NULL;
""");

        migrationBuilder.Sql("""
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AUTH_SESSION_TOKEN_HASH'
    AND object_id = OBJECT_ID(N'dbo.AUTH_SESSION'))
    CREATE UNIQUE INDEX [UX_AUTH_SESSION_TOKEN_HASH] ON dbo.AUTH_SESSION ([token_hash]);
""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AUTH_SESSION_TOKEN_HASH'
    AND object_id = OBJECT_ID(N'dbo.AUTH_SESSION'))
    DROP INDEX [UX_AUTH_SESSION_TOKEN_HASH] ON dbo.AUTH_SESSION;
IF COL_LENGTH(N'dbo.AUTH_SESSION', N'token_hash') IS NOT NULL
    ALTER TABLE dbo.AUTH_SESSION DROP COLUMN [token_hash];
IF COL_LENGTH(N'dbo.AUTH_SESSION', N'replaced_by_session_id') IS NOT NULL
    ALTER TABLE dbo.AUTH_SESSION DROP COLUMN [replaced_by_session_id];
""");
}
