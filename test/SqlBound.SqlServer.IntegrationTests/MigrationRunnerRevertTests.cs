using Microsoft.Data.SqlClient;
using SqlBound.Migrations;

namespace SqlBound.SqlServer.IntegrationTests;

/// <summary>
/// Exercises <c>MigrationRunner.RevertAsync</c> end to end against the shared container.
/// Each test drops the ledger and its tables first so the sequential methods start clean.
/// </summary>
[Collection("SqlServerMigrations")]
public sealed class MigrationRunnerRevertTests(SqlServerFixture fixture)
{
    private readonly SqlServerMigrationLedger _ledger = new();
    private readonly TimeProvider _clock = TimeProvider.System;

    [Fact]
    public async Task Should_RunDownScriptAndRemoveLedgerRow_When_Reverting()
    {
        await using var connection = await ResetAsync("mrr_a", "mrr_b");
        var migrations = new[]
        {
            Migration(20260712100000, "create_a", "CREATE TABLE dbo.mrr_a (id int);"),
            Migration(20260712110000, "create_b", "CREATE TABLE dbo.mrr_b (id int);"),
        };
        await MigrationRunner.RunAsync(connection, _ledger, migrations, _clock, Token);

        var reverted = await MigrationRunner.RevertAsync(connection, _ledger, migrations, Token);

        Assert.Equal(20260712110000, reverted!.Version);
        Assert.True(await TableExistsAsync(connection, "mrr_a"));
        Assert.False(await TableExistsAsync(connection, "mrr_b"));
        Assert.Equal([20260712100000], (await _ledger.GetAppliedAsync(connection, Token)).Select(row => row.Version));
    }

    [Fact]
    public async Task Should_ReturnNull_When_NothingApplied()
    {
        await using var connection = await ResetAsync("mrr_a");
        var migrations = new[] { Migration(20260712100000, "create_a", "CREATE TABLE dbo.mrr_a (id int);") };
        await _ledger.EnsureCreatedAsync(connection, Token);

        Assert.Null(await MigrationRunner.RevertAsync(connection, _ledger, migrations, Token));
    }

    [Fact]
    public async Task Should_ThrowInconsistency_When_TargetMigrationIsIrreversible()
    {
        await using var connection = await ResetAsync("mrr_a");
        var irreversible = new Migration(
            20260712100000, "create_a", "CREATE TABLE dbo.mrr_a (id int);", DownScript: null, Checksum("a"));
        await MigrationRunner.RunAsync(connection, _ledger, [irreversible], _clock, Token);

        await Assert.ThrowsAsync<MigrationInconsistencyException>(
            () => MigrationRunner.RevertAsync(connection, _ledger, [irreversible], Token));
    }

    [Fact]
    public async Task Should_RevertNothingWithoutCreatingTheLedger_When_TheLedgerTableDoesNotExist()
    {
        await using var connection = await ResetAsync();
        var migration = new Migration(20260712100000, "create_a", "SELECT 1;", "SELECT 1;", Checksum("a"));

        Assert.Null(await MigrationRunner.RevertAsync(connection, _ledger, [migration], Token));
        Assert.False(await TableExistsAsync(connection, "_sqlbound_migrations"));
    }

    [Fact]
    public async Task Should_ReportTheScriptError_When_TheRevertErrorClosesTheConnection()
    {
        var migration = new Migration(
            20260712100000, "create_fatal", "CREATE TABLE dbo.mrr_fatal (id int);",
            "DROP TABLE dbo.mrr_fatal; RAISERROR('fatal', 20, 1) WITH LOG;", Checksum("x"));
        await using (var setup = await ResetAsync("mrr_fatal"))
        {
            await MigrationRunner.RunAsync(setup, _ledger, [migration], _clock, Token);
        }

        await using var connection = await fixture.OpenConnectionAsync();
        // Severity 20 ends the session, so the client's rollback finds no connection to roll back on.
        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RevertAsync(connection, _ledger, [migration], Token));

        Assert.IsType<SqlException>(exception.InnerException);
        await using var check = await fixture.OpenConnectionAsync();
        Assert.True(await TableExistsAsync(check, "mrr_fatal"));
        Assert.Single(await _ledger.GetAppliedAsync(check, Token));
    }

    [Fact]
    public async Task Should_FailTheRevert_When_ItRunsPastTheGivenCommandTimeout()
    {
        await using var connection = await ResetAsync("mrr_slow");
        var migration = new Migration(
            20260712100000, "create_slow", "CREATE TABLE dbo.mrr_slow (id int);",
            "WAITFOR DELAY '00:00:03'; DROP TABLE dbo.mrr_slow;", Checksum("s"));
        await MigrationRunner.RunAsync(connection, _ledger, [migration], _clock, Token);

        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RevertAsync(connection, _ledger, [migration], TimeSpan.FromSeconds(1), Token));

        Assert.Equal(-2, Assert.IsType<SqlException>(exception.InnerException).Number); // Timeout.
        Assert.True(await TableExistsAsync(connection, "mrr_slow"));
    }

    [Fact]
    public async Task Should_RevertPastTheConnectionsCommandTimeout_When_NoTimeoutIsGiven()
    {
        var migration = new Migration(
            20260712100000, "create_slow", "CREATE TABLE dbo.mrr_slow (id int);",
            "WAITFOR DELAY '00:00:06'; DROP TABLE dbo.mrr_slow;", Checksum("s"));
        await using (var setup = await ResetAsync("mrr_slow"))
        {
            await MigrationRunner.RunAsync(setup, _ledger, [migration], _clock, Token);
        }

        // The ledger's own commands keep the connection's timeout, so it is long enough for them on a
        // loaded runner; the down-script outlasts it, so it fails if the runner gives scripts that timeout.
        var builder = new SqlConnectionStringBuilder(fixture.GetConnectionString()) { CommandTimeout = 5 };
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);

        var reverted = await MigrationRunner.RevertAsync(connection, _ledger, [migration], Token);

        Assert.Equal(migration, reverted);
    }

    [Fact]
    public async Task Should_RevertAMigrationOnce_When_TwoRevertsRaceForIt()
    {
        var migration = new Migration(
            20260712100000, "create_race", "CREATE TABLE dbo.mrr_race (id int);",
            "WAITFOR DELAY '00:00:01'; DROP TABLE dbo.mrr_race;", Checksum("r"));
        await using (var setup = await ResetAsync("mrr_race"))
        {
            await MigrationRunner.RunAsync(setup, _ledger, [migration], _clock, Token);
        }

        await using var first = await fixture.OpenConnectionAsync();
        await using var second = await fixture.OpenConnectionAsync();
        // The delay keeps the first revert inside its down-script while the second plans its own.

        var reverts = await Task.WhenAll(
            MigrationRunner.RevertAsync(first, _ledger, [migration], Token),
            MigrationRunner.RevertAsync(second, _ledger, [migration], Token));

        Assert.Single(reverts, reverted => reverted is not null);
        Assert.Empty(await _ledger.GetAppliedAsync(first, Token));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Checksum(string seed) => seed.PadRight(64, '0');

    private static Migration Migration(long version, string name, string upScript) =>
        new(version, name, upScript, $"DROP TABLE dbo.{name.Replace("create_", "mrr_")};", Checksum(name));

    private async Task<SqlConnection> ResetAsync(params string[] tables)
    {
        var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        var drops = string.Join("\n", tables.Select(table => $"DROP TABLE IF EXISTS dbo.{table};"));
        command.CommandText = $"DROP TABLE IF EXISTS dbo._sqlbound_migrations;\n{drops}";
        await command.ExecuteNonQueryAsync(Token);
        return connection;
    }

    private static async Task<bool> TableExistsAsync(SqlConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT OBJECT_ID(@name, N'U');";
        command.Parameters.AddWithValue("@name", $"dbo.{table}");
        return await command.ExecuteScalarAsync(Token) is not (null or DBNull);
    }
}
