using LiBot.Infrastructure.Persistence.Migrations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class JobEventMigrationTests
{
    [SqlServerFact]
    public async Task MovesEveryPayloadInOrderAndRejectsInvalidInputWithoutDataLoss()
    {
        var server = Environment.GetEnvironmentVariable("LIBOT_TEST_SQLSERVER")!;
        var database = "LibotMigrationTest_" + Guid.NewGuid().ToString("N");
        var masterBuilder = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false };
        await using var master = new SqlConnection(masterBuilder.ConnectionString);
        await master.OpenAsync();
        await Execute(master, $"CREATE DATABASE [{database}]");
        try
        {
            var dbBuilder = new SqlConnectionStringBuilder(server) { InitialCatalog = database, Pooling = false };
            await using var db = new SqlConnection(dbBuilder.ConnectionString);
            await db.OpenAsync();
            await Execute(db, """
CREATE TABLE dbo.JOB_STEP (Id uniqueidentifier NOT NULL PRIMARY KEY, runtime_data nvarchar(max) NULL);
CREATE TABLE dbo.JOB_EVENT (Id uniqueidentifier NOT NULL PRIMARY KEY, job_step_id uniqueidentifier NOT NULL,
    event_time datetime2(7) NOT NULL, Data nvarchar(max) NULL);
INSERT dbo.JOB_STEP VALUES ('00000000-0000-0000-0000-000000000001', N'not json');
""");
            var sql = ((SqlOperation)new MoveRuntimeDataToJobEvents().UpOperations.Single()).Sql;
            foreach (var invalid in new[] { "not json", "{}", "[null]", "[{\"event_type\":5}]", "[{\"data\":1}]" })
            {
                await using (var setInvalid = new SqlCommand("UPDATE dbo.JOB_STEP SET runtime_data = @value", db))
                {
                    setInvalid.Parameters.AddWithValue("@value", invalid);
                    await setInvalid.ExecuteNonQueryAsync();
                }
                await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
                await Assert.ThrowsAsync<SqlException>(() => Execute(db, sql, tx));
                await tx.RollbackAsync();
                Assert.Equal(invalid, await Scalar(db, "SELECT runtime_data FROM dbo.JOB_STEP"));
                Assert.Equal(0, Convert.ToInt32(await Scalar(db, "SELECT COUNT(*) FROM dbo.JOB_EVENT")));
            }

            await Execute(db, """
UPDATE dbo.JOB_STEP SET runtime_data = N'[{"event_type":"OBSTACLE","data":{"a":1}},{"event_type":"SCAN","data":"text"},{"event_type":"SCAN","data":null}]';
INSERT dbo.JOB_STEP VALUES ('00000000-0000-0000-0000-000000000002', N'[]');
INSERT dbo.JOB_STEP VALUES ('00000000-0000-0000-0000-000000000003', NULL);
INSERT dbo.JOB_EVENT VALUES (NEWID(), '00000000-0000-0000-0000-000000000001', '2020-01-01', N'{"event_type":"MOVE","data":"old"}');
""");
            await using (var tx = (SqlTransaction)await db.BeginTransactionAsync())
            {
                await Execute(db, sql, tx);
                await tx.CommitAsync();
            }
            Assert.Equal(4, Convert.ToInt32(await Scalar(db, "SELECT COUNT(*) FROM dbo.JOB_EVENT")));
            Assert.Equal(0, Convert.ToInt32(await Scalar(db, "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.JOB_STEP') AND name = 'runtime_data'")));
            var values = new List<(string Type, string? Data)>();
            await using var command = new SqlCommand("SELECT Data FROM dbo.JOB_EVENT ORDER BY event_time, Id", db);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var envelope = LiBot.Domain.Job.JobEventDataEnvelope.Read(reader.GetString(0));
                values.Add((envelope.EventType, envelope.Data));
            }
            Assert.Equal(new[] { "MOVE", "OBSTACLE", "SCAN", "SCAN" }, values.Select(x => x.Type));
            Assert.Equal("{\"a\":1}", values[1].Data);
            Assert.Equal("text", values[2].Data);
            Assert.Null(values[3].Data);
        }
        finally
        {
            await Execute(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
        }
    }

    [SqlServerFact]
    public async Task WorkflowMigrationRenamesExecutionModeWithoutChangingOtherData()
    {
        var server = Environment.GetEnvironmentVariable("LIBOT_TEST_SQLSERVER")!;
        var database = "LibotMigrationTest_" + Guid.NewGuid().ToString("N");
        var masterBuilder = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false };
        await using var master = new SqlConnection(masterBuilder.ConnectionString);
        await master.OpenAsync();
        await Execute(master, $"CREATE DATABASE [{database}]");
        try
        {
            var dbBuilder = new SqlConnectionStringBuilder(server) { InitialCatalog = database, Pooling = false };
            await using var db = new SqlConnection(dbBuilder.ConnectionString);
            await db.OpenAsync();
            await Execute(db, """
CREATE TABLE dbo.WORKFLOW_STEP (configuration nvarchar(max) NOT NULL);
CREATE TABLE dbo.JOB_STEP (configuration nvarchar(max) NOT NULL);
CREATE TABLE dbo.JOB (scope_context nvarchar(max) NOT NULL);
INSERT dbo.WORKFLOW_STEP VALUES (N'{"params":{"payload":{"runtime_id":"${runtime_id}","runtimeId":"real","ref":"${runtimeId}","other":"keep"}}}');
INSERT dbo.JOB_STEP VALUES (N'{"payload":{"runtime_id":"real","execution_mode":"sim","book":"A"}}');
INSERT dbo.JOB VALUES (N'{"runtime_id":"real","runtimeId":"sim","other":"keep"}');
""");
            var sql = ((SqlOperation)new RenameWorkflowExecutionMode().UpOperations.Single()).Sql;
            await Execute(db, sql);
            Assert.Equal("${execution_mode}", await Scalar(db, "SELECT JSON_VALUE(configuration, '$.params.payload.execution_mode') FROM dbo.WORKFLOW_STEP"));
            Assert.Equal("keep", await Scalar(db, "SELECT JSON_VALUE(configuration, '$.params.payload.other') FROM dbo.WORKFLOW_STEP"));
            Assert.Equal("${execution_mode}", await Scalar(db, "SELECT JSON_VALUE(configuration, '$.params.payload.ref') FROM dbo.WORKFLOW_STEP"));
            Assert.Equal(DBNull.Value, await Scalar(db, "SELECT JSON_VALUE(configuration, '$.params.payload.runtimeId') FROM dbo.WORKFLOW_STEP"));
            Assert.Equal(DBNull.Value, await Scalar(db, "SELECT JSON_VALUE(configuration, '$.params.payload.runtime_id') FROM dbo.WORKFLOW_STEP"));
            Assert.Equal("sim", await Scalar(db, "SELECT JSON_VALUE(configuration, '$.payload.execution_mode') FROM dbo.JOB_STEP"));
            Assert.Equal("A", await Scalar(db, "SELECT JSON_VALUE(configuration, '$.payload.book') FROM dbo.JOB_STEP"));
            Assert.Equal(DBNull.Value, await Scalar(db, "SELECT JSON_VALUE(configuration, '$.payload.runtime_id') FROM dbo.JOB_STEP"));
            Assert.Equal("real", await Scalar(db, "SELECT JSON_VALUE(scope_context, '$.execution_mode') FROM dbo.JOB"));
            Assert.Equal("keep", await Scalar(db, "SELECT JSON_VALUE(scope_context, '$.other') FROM dbo.JOB"));
            Assert.Equal(DBNull.Value, await Scalar(db, "SELECT JSON_VALUE(scope_context, '$.runtime_id') FROM dbo.JOB"));
            Assert.Equal(DBNull.Value, await Scalar(db, "SELECT JSON_VALUE(scope_context, '$.runtimeId') FROM dbo.JOB"));
        }
        finally
        {
            await Execute(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
        }
    }

    private static async Task Execute(SqlConnection connection, string sql, SqlTransaction? transaction = null)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> Scalar(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}

public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LIBOT_TEST_SQLSERVER")))
            Skip = "Set LIBOT_TEST_SQLSERVER to a SQL Server connection allowed to create temporary databases.";
    }
}
