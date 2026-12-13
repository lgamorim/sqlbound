using global::Npgsql;
using SqlBound.Migrations;

namespace SqlBound.Npgsql.IntegrationTests;

/// <summary>End-to-end run and revert against PostgreSQL through <see cref="MigrationRunner"/>.</summary>
[Collection("PostgresMigrations")]
public sealed class NpgsqlMigrationRunnerTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Should_ApplyThenRevertMigration()
    {
        await using var connection = await ResetAsync("pg_widgets");
        var ledger = new NpgsqlMigrationLedger();
        var migrations = new[]
        {
            new Migration(20260712100000, "create_widgets",
                "CREATE TABLE pg_widgets (id integer PRIMARY KEY);", "DROP TABLE pg_widgets;", "aaa"),
        };

        var applied = await MigrationRunner.RunAsync(connection, ledger, migrations, TimeProvider.System, Token);

        Assert.Single(applied);
        Assert.True(await TableExistsAsync(connection, "pg_widgets"));

        var reverted = await MigrationRunner.RevertAsync(connection, ledger, migrations, Token);

        Assert.Equal(20260712100000, reverted!.Version);
        Assert.False(await TableExistsAsync(connection, "pg_widgets"));
        Assert.Empty(await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReportTheScriptError_When_TheErrorClosesTheConnection()
    {
        await using (await ResetAsync("mr_fatal"))
        {
        }

        await using var connection = await fixture.OpenConnectionAsync();
        // Terminating its own backend breaks the connection, so the client's rollback has nothing to roll back on.
        var migration = new Migration(
            20260712100000, "fatal", "CREATE TABLE mr_fatal (id int); SELECT pg_terminate_backend(pg_backend_pid());",
            null, "fatal".PadRight(64, '0'));

        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, new NpgsqlMigrationLedger(), [migration], TimeProvider.System, Token));

        Assert.IsAssignableFrom<System.Data.Common.DbException>(exception.InnerException);
        await using var check = await fixture.OpenConnectionAsync();
        Assert.False(await TableExistsAsync(check, "mr_fatal"));
    }

    [Fact]
    public async Task Should_ApplyAMigrationOnce_When_TwoRunsRaceForIt()
    {
        await using (await ResetAsync("mr_race"))
        {
        }

        await using var first = await fixture.OpenConnectionAsync();
        await using var second = await fixture.OpenConnectionAsync();
        var ledger = new NpgsqlMigrationLedger();
        // The delay keeps the first run inside its migration while the second plans its own.
        var migration = new Migration(
            20260712100000, "race", "SELECT pg_sleep(1); CREATE TABLE mr_race (id int);", null, "race".PadRight(64, '0'));

        var runs = await Task.WhenAll(
            MigrationRunner.RunAsync(first, ledger, [migration], TimeProvider.System, Token),
            MigrationRunner.RunAsync(second, ledger, [migration], TimeProvider.System, Token));

        Assert.Equal(1, runs.Sum(applied => applied.Count));
        Assert.Single(await ledger.GetAppliedAsync(first, Token));
    }

    [Fact]
    public async Task Should_RunTheUpScriptOutsideATransaction_When_ItOptsOut()
    {
        await using var connection = await ResetAsync("mr_concurrent");
        var ledger = new NpgsqlMigrationLedger();

        var applied = await MigrationRunner.RunAsync(
            connection, ledger, [CreateTable, ConcurrentIndex], TimeProvider.System, Token);

        Assert.Equal(2, applied.Count);
        Assert.True(await TableExistsAsync(connection, "ix_mr_concurrent"));
    }

    [Fact]
    public async Task Should_RunTheDownScriptOutsideATransaction_When_ItOptsOut()
    {
        await using var connection = await ResetAsync("mr_concurrent");
        var ledger = new NpgsqlMigrationLedger();
        await MigrationRunner.RunAsync(connection, ledger, [CreateTable, ConcurrentIndex], TimeProvider.System, Token);

        var reverted = await MigrationRunner.RevertAsync(connection, ledger, [CreateTable, ConcurrentIndex], Token);

        Assert.Equal(ConcurrentIndex, reverted);
        Assert.False(await TableExistsAsync(connection, "ix_mr_concurrent"));
    }

    [Theory]
    [InlineData("CREATE INDEX CONCURRENTLY ix_mr_concurrent ON mr_concurrent (id);")]
    [InlineData("SELECT 1;\n-- sqlbound:no-transaction\nCREATE INDEX CONCURRENTLY ix_mr_concurrent ON mr_concurrent (id);")]
    [InlineData("-- sqlbound: no-transaction\nCREATE INDEX CONCURRENTLY ix_mr_concurrent ON mr_concurrent (id);")]
    public async Task Should_RunTheScriptInATransaction_When_ItsFirstLineIsNotTheHeader(string script)
    {
        await using var connection = await ResetAsync("mr_concurrent");
        var ledger = new NpgsqlMigrationLedger();
        var create = new Migration(
            20260712100000, "create", "CREATE TABLE mr_concurrent (id int);", null, "create".PadRight(64, '0'));
        var index = new Migration(20260712110000, "index", script, null, "index".PadRight(64, '0'));

        var exception = await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, ledger, [create, index], TimeProvider.System, Token));

        Assert.Equal("25001", Assert.IsType<PostgresException>(exception.InnerException).SqlState); // Active transaction.
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Migration CreateTable { get; } = new(
        20260712100000, "create", "CREATE TABLE mr_concurrent (id int);", null, "create".PadRight(64, '0'));

    private static Migration ConcurrentIndex { get; } = new(
        20260712110000, "index",
        "-- sqlbound:no-transaction\nCREATE INDEX CONCURRENTLY ix_mr_concurrent ON mr_concurrent (id);",
        "-- sqlbound:no-transaction\nDROP INDEX CONCURRENTLY ix_mr_concurrent;",
        "index".PadRight(64, '0'));

    private async Task<NpgsqlConnection> ResetAsync(string table)
    {
        var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP TABLE IF EXISTS _sqlbound_migrations; DROP TABLE IF EXISTS {table};";
        await command.ExecuteNonQueryAsync(Token);
        return connection;
    }

    private static async Task<bool> TableExistsAsync(NpgsqlConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT to_regclass(@name) IS NOT NULL;";
        command.Parameters.AddWithValue("@name", table);
        return await command.ExecuteScalarAsync(Token) is true;
    }
}
