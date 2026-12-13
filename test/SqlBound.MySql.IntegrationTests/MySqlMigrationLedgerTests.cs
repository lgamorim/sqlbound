using MySqlConnector;
using SqlBound.Migrations;

namespace SqlBound.MySql.IntegrationTests;

/// <summary>
/// Exercises <see cref="MySqlMigrationLedger"/> against the shared container. Ledger and runner
/// tests share the <c>_sqlbound_migrations</c> table, so they run sequentially in one collection;
/// each drops the table first.
/// </summary>
[Collection("MySqlMigrations")]
public sealed class MySqlMigrationLedgerTests(MySqlFixture fixture)
{
    [Fact]
    public async Task Should_CreateLedgerAndReadEmpty_When_NoMigrationsApplied()
    {
        await using var connection = await ResetAsync();
        var ledger = new MySqlMigrationLedger();

        await ledger.EnsureCreatedAsync(connection, Token);

        Assert.Empty(await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_RecordAppliedMigrationsAndReadThemBackOrderedByVersion()
    {
        await using var connection = await ResetAsync();
        var ledger = new MySqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var second = new AppliedMigration(20260712150000, "second", "bbb", new DateTime(2026, 7, 12, 15, 0, 0), 12);
        var first = new AppliedMigration(20260712143000, "first", "aaa", new DateTime(2026, 7, 12, 14, 30, 0), 7);
        await ledger.RecordAppliedAsync(connection, null, second, Token);
        await ledger.RecordAppliedAsync(connection, null, first, Token);

        Assert.Equal([first, second], await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_RemoveOnlyTheNamedMigration_When_RemoveCalled()
    {
        await using var connection = await ResetAsync();
        var ledger = new MySqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var first = new AppliedMigration(20260712143000, "first", "aaa", new DateTime(2026, 7, 12, 14, 30, 0), 7);
        var second = new AppliedMigration(20260712150000, "second", "bbb", new DateTime(2026, 7, 12, 15, 0, 0), 12);
        await ledger.RecordAppliedAsync(connection, null, first, Token);
        await ledger.RecordAppliedAsync(connection, null, second, Token);

        await ledger.RemoveAsync(connection, null, second.Version, Token);

        Assert.Equal([first], await ledger.GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReadEmpty_When_TheLedgerTableDoesNotExist()
    {
        await using var connection = await ResetAsync();

        Assert.Empty(await new MySqlMigrationLedger().GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReadBackTheUtcTimeToTheMicrosecond_When_AMigrationIsRecorded()
    {
        await using var connection = await ResetAsync();
        var ledger = new MySqlMigrationLedger();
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
        var ledger = new MySqlMigrationLedger();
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
    public async Task Should_Throw_When_TheUserCannotReadTheLedger()
    {
        await using var connection = await ResetAsync();
        var ledger = new MySqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var root = new MySqlConnectionStringBuilder(fixture.GetConnectionString()) { UserID = "root" };
        await using (var admin = new MySqlConnection(root.ConnectionString))
        {
            await admin.OpenAsync(Token);
            await using var command = admin.CreateCommand();
            // information_schema hides every table this user has no privilege on, the ledger included.
            command.CommandText =
                $"""
                CREATE USER IF NOT EXISTS 'sqlbound_no_ledger'@'%' IDENTIFIED BY 'no-ledger';
                GRANT SELECT ON `{connection.Database}`.items TO 'sqlbound_no_ledger'@'%';
                """;
            await command.ExecuteNonQueryAsync(Token);
        }

        var builder = new MySqlConnectionStringBuilder(fixture.GetConnectionString())
        {
            UserID = "sqlbound_no_ledger",
            Password = "no-ledger",
        };
        await using var restricted = new MySqlConnection(builder.ConnectionString);
        await restricted.OpenAsync(Token);

        await Assert.ThrowsAsync<MySqlException>(() => ledger.GetAppliedAsync(restricted, Token));
    }

    [Fact]
    public async Task Should_Throw_When_TheConnectionHasNoDatabase()
    {
        var builder = new MySqlConnectionStringBuilder(fixture.GetConnectionString()) { Database = "" };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);

        await Assert.ThrowsAsync<MySqlException>(() => new MySqlMigrationLedger().GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReadTheStoredTimeAsUtc_When_TheConnectionTagsTimesAsLocal()
    {
        await using var connection = await ResetAsync();
        var ledger = new MySqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var appliedOnUtc = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Utc);
        Assert.SkipWhen(
            TimeZoneInfo.Local.GetUtcOffset(appliedOnUtc) == TimeSpan.Zero,
            "The local zone is UTC on this date, so a time tagged local reads the same as UTC.");
        await ledger.RecordAppliedAsync(
            connection, null, new AppliedMigration(20260712143000, "first", "aaa", appliedOnUtc, 7), Token);
        var builder = new MySqlConnectionStringBuilder(fixture.GetConnectionString()) { DateTimeKind = MySqlDateTimeKind.Local };
        await using var local = new MySqlConnection(builder.ConnectionString);
        await local.OpenAsync(Token);

        var read = Assert.Single(await ledger.GetAppliedAsync(local, Token));

        Assert.Equal(appliedOnUtc, read.AppliedOnUtc);
    }

    [Fact]
    public async Task Should_RecordTheUtcTime_When_TheConnectionTagsTimesAsLocal()
    {
        await using var connection = await ResetAsync();
        var ledger = new MySqlMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        var appliedOnUtc = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Utc);
        var builder = new MySqlConnectionStringBuilder(fixture.GetConnectionString()) { DateTimeKind = MySqlDateTimeKind.Local };
        await using var local = new MySqlConnection(builder.ConnectionString);
        await local.OpenAsync(Token);

        await ledger.RecordAppliedAsync(
            local, null, new AppliedMigration(20260712143000, "first", "aaa", appliedOnUtc, 7), Token);

        Assert.Equal(appliedOnUtc, Assert.Single(await ledger.GetAppliedAsync(connection, Token)).AppliedOnUtc);
    }

    [Fact]
    public async Task Should_WaitForTheLock_When_AnotherConnectionHoldsIt()
    {
        await using var first = await fixture.OpenConnectionAsync();
        await using var second = await fixture.OpenConnectionAsync();
        var ledger = new MySqlMigrationLedger();
        var held = await ledger.AcquireLockAsync(first, Token);

        var waiting = ledger.AcquireLockAsync(second, Token);
        var acquiredWhileHeld = await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromMilliseconds(500), Token)) == waiting;
        await held.DisposeAsync();
        await using var acquired = await waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.False(acquiredWhileHeld);
    }

    [Fact]
    public async Task Should_FailToLock_When_TheConnectionHasNoDatabase()
    {
        var builder = new MySqlConnectionStringBuilder(fixture.GetConnectionString()) { Database = "" };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);

        var exception = await Assert.ThrowsAsync<MigrationLockException>(
            () => new MySqlMigrationLedger().AcquireLockAsync(connection, Token));

        Assert.Contains("database", exception.Message);
    }

    [Fact]
    public async Task Should_StopWaitingForTheLock_When_TheWaitIsCancelled()
    {
        // The waiting connection is opened first, so it is disposed last, after the lock is released:
        // a wait that ignored cancellation then ends, and the test fails instead of hanging.
        await using var second = await fixture.OpenConnectionAsync();
        await using var first = await fixture.OpenConnectionAsync();
        var ledger = new MySqlMigrationLedger();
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

    private async Task<MySqlConnection> ResetAsync()
    {
        var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE IF EXISTS _sqlbound_migrations;";
        await command.ExecuteNonQueryAsync(Token);
        return connection;
    }
}
