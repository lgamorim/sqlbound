using MySqlConnector;
using SqlBound.Migrations;

namespace SqlBound.MySql.IntegrationTests;

/// <summary>
/// End-to-end run and revert against MySQL through <see cref="MigrationRunner"/>. MySQL commits DDL
/// implicitly (ADR 0007), so the runner applies each migration without a transaction; this proves
/// that non-transactional path applies and reverts correctly.
/// </summary>
[Collection("MySqlMigrations")]
public sealed class MySqlMigrationRunnerTests(MySqlFixture fixture)
{
    [Fact]
    public async Task Should_ApplyThenRevertMigration()
    {
        await using var connection = await ResetAsync("my_widgets");
        var ledger = new MySqlMigrationLedger();
        var migrations = new[]
        {
            new Migration(20260712100000, "create_widgets",
                "CREATE TABLE my_widgets (id INT PRIMARY KEY);", "DROP TABLE my_widgets;", "aaa"),
        };

        var applied = await MigrationRunner.RunAsync(connection, ledger, migrations, TimeProvider.System, Token);

        Assert.Single(applied);
        Assert.True(await TableExistsAsync(connection, "my_widgets"));

        var reverted = await MigrationRunner.RevertAsync(connection, ledger, migrations, Token);

        Assert.Equal(20260712100000, reverted!.Version);
        Assert.False(await TableExistsAsync(connection, "my_widgets"));
        Assert.Empty(await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ApplyAMigrationOnce_When_TwoRunsRaceForIt()
    {
        await using (await ResetAsync("my_race"))
        {
        }

        await using var first = await fixture.OpenConnectionAsync();
        await using var second = await fixture.OpenConnectionAsync();
        var ledger = new MySqlMigrationLedger();
        // The delay keeps the first run inside its migration while the second plans its own.
        var migration = new Migration(
            20260712100000, "race", "DO SLEEP(1); CREATE TABLE my_race (id int);", null, "race".PadRight(64, '0'));

        var runs = await Task.WhenAll(
            MigrationRunner.RunAsync(first, ledger, [migration], TimeProvider.System, Token),
            MigrationRunner.RunAsync(second, ledger, [migration], TimeProvider.System, Token));

        Assert.Equal(1, runs.Sum(applied => applied.Count));
        Assert.Single(await ledger.GetAppliedAsync(first, Token));
    }

    [Fact]
    public async Task Should_ReleaseTheLock_When_AScriptChangesTheDatabase()
    {
        await using (var reset = await ResetAsync("my_use"))
        {
        }

        var builder = new MySqlConnectionStringBuilder(fixture.GetConnectionString()) { UserID = "root" };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE DATABASE IF NOT EXISTS sqlbound_other;";
            await command.ExecuteNonQueryAsync(Token);
        }

        var ledger = new MySqlMigrationLedger();
        // The ledger write then fails, as the ledger is not in sqlbound_other, and the lock must still be released.
        var migration = new Migration(20260712100000, "use", "USE sqlbound_other;", null, "use".PadRight(64, '0'));
        await Assert.ThrowsAsync<MigrationExecutionException>(
            () => MigrationRunner.RunAsync(connection, ledger, [migration], TimeProvider.System, Token));

        await using var other = await fixture.OpenConnectionAsync();
        await using var acquired = await ledger.AcquireLockAsync(other, Token).WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<MySqlConnection> ResetAsync(string table)
    {
        var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP TABLE IF EXISTS _sqlbound_migrations; DROP TABLE IF EXISTS {table};";
        await command.ExecuteNonQueryAsync(Token);
        return connection;
    }

    private static async Task<bool> TableExistsAsync(MySqlConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = @name;";
        command.Parameters.AddWithValue("@name", table);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Token)) > 0;
    }
}
