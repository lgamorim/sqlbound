using global::Npgsql;
using SqlBound.Migrations;

namespace SqlBound.Npgsql.IntegrationTests;

/// <summary>
/// Exercises <see cref="NpgsqlMigrationLedger"/> against the shared container. Ledger and runner
/// tests share the <c>_sqlbound_migrations</c> table, so they run sequentially in one collection;
/// each drops the table first.
/// </summary>
[Collection("PostgresMigrations")]
public sealed class NpgsqlMigrationLedgerTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Should_CreateLedgerAndReadEmpty_When_NoMigrationsApplied()
    {
        await using var connection = await ResetAsync();
        var ledger = new NpgsqlMigrationLedger();

        await ledger.EnsureCreatedAsync(connection, Token);

        Assert.Empty(await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_RecordAppliedMigrationsAndReadThemBackOrderedByVersion()
    {
        await using var connection = await ResetAsync();
        var ledger = new NpgsqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var second = new AppliedMigration(20260712150000, "second", "bbb", new DateTime(2026, 7, 12, 15, 0, 0, DateTimeKind.Utc), 12);
        var first = new AppliedMigration(20260712143000, "first", "aaa", new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Utc), 7);
        await ledger.RecordAppliedAsync(connection, null, second, Token);
        await ledger.RecordAppliedAsync(connection, null, first, Token);

        Assert.Equal([first, second], await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_RemoveOnlyTheNamedMigration_When_RemoveCalled()
    {
        await using var connection = await ResetAsync();
        var ledger = new NpgsqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var first = new AppliedMigration(20260712143000, "first", "aaa", new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Utc), 7);
        var second = new AppliedMigration(20260712150000, "second", "bbb", new DateTime(2026, 7, 12, 15, 0, 0, DateTimeKind.Utc), 12);
        await ledger.RecordAppliedAsync(connection, null, first, Token);
        await ledger.RecordAppliedAsync(connection, null, second, Token);

        await ledger.RemoveAsync(connection, null, second.Version, Token);

        Assert.Equal([first], await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReadEmpty_When_TheLedgerTableDoesNotExist()
    {
        await using var connection = await ResetAsync();

        Assert.Empty(await new NpgsqlMigrationLedger().GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReadBackTheUtcTimeToTheMicrosecond_When_AMigrationIsRecorded()
    {
        await using var connection = await ResetAsync();
        var ledger = new NpgsqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var appliedOnUtc = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Utc).AddTicks(1_234_560);
        await ledger.RecordAppliedAsync(
            connection, null, new AppliedMigration(20260712143000, "first", "aaa", appliedOnUtc, 7), Token);

        var read = Assert.Single(await ledger.GetAppliedAsync(connection, Token));

        Assert.Equal(appliedOnUtc, read.AppliedOnUtc);
        Assert.Equal(DateTimeKind.Utc, read.AppliedOnUtc.Kind);
    }

    [Fact]
    public async Task Should_StoreTheUtcInstant_When_TheRecordedTimeIsLocal()
    {
        await using var connection = await ResetAsync();
        var ledger = new NpgsqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var local = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Local);
        Assert.SkipWhen(
            TimeZoneInfo.Local.GetUtcOffset(local) == TimeSpan.Zero,
            "The local zone is UTC on this date, so a local time converts to itself.");
        await ledger.RecordAppliedAsync(
            connection, null, new AppliedMigration(20260712143000, "first", "aaa", local, 7), Token);

        var read = Assert.Single(await ledger.GetAppliedAsync(connection, Token));

        Assert.Equal(local.ToUniversalTime(), read.AppliedOnUtc);
        Assert.Equal(DateTimeKind.Utc, read.AppliedOnUtc.Kind);
    }

    [Fact]
    public async Task Should_Throw_When_TheRoleCannotReadTheLedger()
    {
        await using var connection = await ResetAsync();
        var ledger = new NpgsqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        await ExecuteAsync(
            connection,
            """
            DO $$ BEGIN
                IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'sqlbound_no_ledger') THEN
                    CREATE ROLE sqlbound_no_ledger;
                END IF;
            END $$;
            SET ROLE sqlbound_no_ledger;
            """);

        try
        {
            // The role sees the table in pg_class but has no privilege on it.
            await Assert.ThrowsAsync<PostgresException>(() => ledger.GetAppliedAsync(connection, Token));
        }
        finally
        {
            await ExecuteAsync(connection, "RESET ROLE;");
        }
    }

    [Fact]
    public async Task Should_WaitForTheLock_When_AnotherConnectionHoldsIt()
    {
        await using var first = await fixture.OpenConnectionAsync();
        await using var second = await fixture.OpenConnectionAsync();
        var ledger = new NpgsqlMigrationLedger();
        var held = await ledger.AcquireLockAsync(first, Token);

        var waiting = ledger.AcquireLockAsync(second, Token);
        var acquiredWhileHeld = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromMilliseconds(500), Token)) == waiting;
        await held.DisposeAsync();
        await using var acquired = await waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.False(acquiredWhileHeld);
    }

    [Fact]
    public async Task Should_StopWaitingForTheLock_When_TheWaitIsCancelled()
    {
        // The waiting connection is opened first, so it is disposed last, after the lock is released:
        // a wait that ignored cancellation then ends, and the test fails instead of hanging.
        await using var second = await fixture.OpenConnectionAsync();
        await using var first = await fixture.OpenConnectionAsync();
        var ledger = new NpgsqlMigrationLedger();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var held = await ledger.AcquireLockAsync(first, Token);
        try
        {
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => ledger.AcquireLockAsync(second, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(10), Token));
        }
        finally
        {
            // Released explicitly: a pooled connection keeps its session, and the lock, when disposed.
            await held.DisposeAsync();
        }

        // The cancelled wait does not take the lock later: once released, a third connection gets it.
        await using var third = await fixture.OpenConnectionAsync();
        await using var acquired = await ledger.AcquireLockAsync(third, Token).WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }

    private async Task<NpgsqlConnection> ResetAsync()
    {
        var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE IF EXISTS _sqlbound_migrations;";
        await command.ExecuteNonQueryAsync(Token);
        return connection;
    }
}
