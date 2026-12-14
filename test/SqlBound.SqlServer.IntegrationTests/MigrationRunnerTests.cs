using Microsoft.Data.SqlClient;
using SqlBound.Migrations;

namespace SqlBound.SqlServer.IntegrationTests;

/// <summary>
/// Exercises <see cref="MigrationRunner"/> end to end against the shared container with the real
/// SQL Server ledger. Each test drops the ledger and the tables its migrations create, so the
/// sequential methods start from a clean slate.
/// </summary>
[Collection("SqlServerMigrations")]
public sealed class MigrationRunnerTests(SqlServerFixture fixture)
{
    private readonly SqlServerMigrationLedger _ledger = new();
    private readonly TimeProvider _clock = TimeProvider.System;

    [Fact]
    public async Task Should_ApplyAllPendingMigrations_When_Run()
    {
        await using var connection = await ResetAsync("mr_a", "mr_b");
        var migrations = new[]
        {
            Migration(20260712100000, "create_a", "CREATE TABLE dbo.mr_a (id int);", "aaa"),
            Migration(20260712110000, "create_b", "CREATE TABLE dbo.mr_b (id int);", "bbb"),
        };

        var applied = await MigrationRunner.RunAsync(connection, _ledger, migrations, _clock, Token);

        Assert.Equal([20260712100000, 20260712110000], applied.Select(migration => migration.Version));
        Assert.True(await TableExistsAsync(connection, "mr_a"));
        Assert.True(await TableExistsAsync(connection, "mr_b"));
        Assert.Equal(2, (await _ledger.GetAppliedAsync(connection, Token)).Count);
    }

    [Fact]
    public async Task Should_ApplyNothing_When_AlreadyUpToDate()
    {
        await using var connection = await ResetAsync("mr_a");
        var migrations = new[] { Migration(20260712100000, "create_a", "CREATE TABLE dbo.mr_a (id int);", "aaa") };
        await MigrationRunner.RunAsync(connection, _ledger, migrations, _clock, Token);

        var second = await MigrationRunner.RunAsync(connection, _ledger, migrations, _clock, Token);

        Assert.Empty(second);
        Assert.Single(await _ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_RollBackFailedMigrationAndStop_When_AScriptErrors()
    {
        await using var connection = await ResetAsync("mr_a", "mr_bad");
        var migrations = new[]
        {
            Migration(20260712100000, "create_a", "CREATE TABLE dbo.mr_a (id int);", "aaa"),
            Migration(20260712110000, "broken", "CREATE TABLE dbo.mr_bad (id int) THIS IS NOT SQL;", "bad"),
        };

        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, _ledger, migrations, _clock, Token));

        Assert.Equal(20260712110000, exception.Version);
        Assert.True(await TableExistsAsync(connection, "mr_a"));
        Assert.False(await TableExistsAsync(connection, "mr_bad"));
        Assert.Single(await _ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ThrowInconsistency_When_AnAppliedMigrationHasBeenEdited()
    {
        await using var connection = await ResetAsync("mr_a");
        await MigrationRunner.RunAsync(
            connection, _ledger,
            [Migration(20260712100000, "create_a", "CREATE TABLE dbo.mr_a (id int);", "aaa")],
            _clock, Token);

        await Assert.ThrowsAsync<MigrationInconsistencyException>(
            () => MigrationRunner.RunAsync(
                connection, _ledger,
                [Migration(20260712100000, "create_a", "CREATE TABLE dbo.mr_a (id int, extra int);", "edited")],
                _clock, Token));
    }

    [Fact]
    public async Task Should_ReportTheScriptError_When_TheErrorClosesTheConnection()
    {
        await using (await ResetAsync("mr_fatal"))
        {
        }

        await using var connection = await fixture.OpenConnectionAsync();
        // Severity 20 ends the session, so the client's rollback finds no connection to roll back on.
        var migration = Migration(
            20260712100000, "fatal", "CREATE TABLE dbo.mr_fatal (id int); RAISERROR('fatal', 20, 1) WITH LOG;", "fatal");

        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, _ledger, [migration], _clock, Token));

        Assert.IsType<SqlException>(exception.InnerException);
        await using var check = await fixture.OpenConnectionAsync();
        Assert.False(await TableExistsAsync(check, "mr_fatal"));
        Assert.Empty(await _ledger.GetAppliedAsync(check, Token));
    }

    [Fact]
    public async Task Should_RunPastTheConnectionsCommandTimeout_When_NoTimeoutIsGiven()
    {
        await using (await ResetAsync())
        {
        }

        // The ledger's own commands keep the connection's timeout, so it is long enough for them on a
        // loaded runner; the script outlasts it, so it fails if the runner gives scripts that timeout.
        var builder = new SqlConnectionStringBuilder(fixture.GetConnectionString()) { CommandTimeout = 5 };
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);
        var migration = Migration(20260712100000, "slow", "WAITFOR DELAY '00:00:06';", "slow");

        var applied = await MigrationRunner.RunAsync(connection, _ledger, [migration], _clock, Token);

        Assert.Single(applied);
    }

    [Fact]
    public async Task Should_FailTheMigration_When_ItRunsPastTheGivenCommandTimeout()
    {
        await using var connection = await ResetAsync();
        var migration = Migration(20260712100000, "slow", "WAITFOR DELAY '00:00:03';", "slow");

        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, _ledger, [migration], _clock, TimeSpan.FromSeconds(1), Token));

        Assert.Equal(-2, Assert.IsType<SqlException>(exception.InnerException).Number); // Timeout.
        Assert.Empty(await _ledger.GetAppliedAsync(connection, Token));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(-TimeSpan.TicksPerSecond)]
    public async Task Should_ThrowArgumentOutOfRange_When_TheCommandTimeoutIsNotPositive(long ticks)
    {
        await using var connection = await ResetAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => MigrationRunner.RunAsync(connection, _ledger, [], _clock, TimeSpan.FromTicks(ticks), Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => MigrationRunner.RevertAsync(connection, _ledger, [], TimeSpan.FromTicks(ticks), Token));
    }

    [Fact]
    public async Task Should_ThrowArgumentOutOfRange_When_TheCommandTimeoutIsMoreSecondsThanAnIntHolds()
    {
        await using var connection = await ResetAsync();
        var tooLong = TimeSpan.FromSeconds(int.MaxValue) + TimeSpan.FromSeconds(1);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => MigrationRunner.RunAsync(connection, _ledger, [], _clock, tooLong, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => MigrationRunner.RevertAsync(connection, _ledger, [], tooLong, Token));
    }

    [Fact]
    public async Task Should_AcceptTheCommandTimeout_When_ItIsExactlyAsManySecondsAsAnIntHolds()
    {
        await using var connection = await ResetAsync();
        var longest = TimeSpan.FromSeconds(int.MaxValue);

        var applied = await MigrationRunner.RunAsync(connection, _ledger, [], _clock, longest, Token);
        var reverted = await MigrationRunner.RevertAsync(connection, _ledger, [], longest, Token);

        Assert.Empty(applied);
        Assert.Null(reverted);
    }

    [Fact]
    public async Task Should_RoundTheCommandTimeoutUp_When_ItIsLessThanASecond()
    {
        await using var connection = await ResetAsync();
        // Truncated, half a second would be 0 seconds, which means no limit, and the script would finish.
        var migration = Migration(20260712100000, "slow", "WAITFOR DELAY '00:00:03';", "slow");

        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, _ledger, [migration], _clock, TimeSpan.FromMilliseconds(500), Token));

        Assert.Equal(-2, Assert.IsType<SqlException>(exception.InnerException).Number); // Timeout.
    }

    [Fact]
    public async Task Should_ApplyAMigrationOnce_When_TwoRunsRaceForIt()
    {
        await using (await ResetAsync("mr_race"))
        {
        }

        await using var first = await fixture.OpenConnectionAsync();
        await using var second = await fixture.OpenConnectionAsync();
        // The delay keeps the first run inside its migration while the second plans its own.
        var migration = Migration(20260712100000, "race", "WAITFOR DELAY '00:00:01'; CREATE TABLE dbo.mr_race (id int);", "race");

        var runs = await Task.WhenAll(
            MigrationRunner.RunAsync(first, _ledger, [migration], _clock, Token),
            MigrationRunner.RunAsync(second, _ledger, [migration], _clock, Token));

        Assert.Equal(1, runs.Sum(applied => applied.Count));
        Assert.Single(await _ledger.GetAppliedAsync(first, Token));
    }

    [Fact]
    public async Task Should_KeepWhatRanAndRecordNothing_When_AScriptOutsideATransactionFails()
    {
        await using var connection = await ResetAsync("mr_notx");
        var migration = Migration(
            20260712100000, "notx", "-- sqlbound:no-transaction\nCREATE TABLE dbo.mr_notx (id int);\nSELECT 1 / 0;", "notx");

        await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, _ledger, [migration], _clock, Token));

        Assert.True(await TableExistsAsync(connection, "mr_notx"));
        Assert.Empty(await _ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReleaseTheLock_When_AScriptChangesTheDatabase()
    {
        await using var connection = await ResetAsync();
        // The ledger write then fails, as the ledger is not in tempdb, and the lock must still be released.
        var migration = Migration(20260712100000, "use", "USE tempdb;", "use");
        await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, _ledger, [migration], _clock, Token));

        await using var other = await fixture.OpenConnectionAsync();
        await using var acquired = await _ledger.AcquireLockAsync(other, Token).WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Migration Migration(long version, string name, string upScript, string checksum) =>
        // Real checksums are 64-char SHA-256 hex; pad so the CHAR(64) ledger column round-trips exactly.
        new(version, name, upScript, $"DROP TABLE dbo.{name};", checksum.PadRight(64, '0'));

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
