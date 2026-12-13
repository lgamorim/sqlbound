using Microsoft.Data.SqlClient;
using SqlBound.Migrations;

namespace SqlBound.SqlServer.IntegrationTests;

/// <summary>
/// Exercises <see cref="SqlServerMigrationLedger"/> against the shared container. The methods run
/// sequentially (one xunit collection) and each drops the ledger table first, so they do not
/// observe one another's rows; the describe suites run in parallel but only read other tables.
/// </summary>
[Collection("SqlServerMigrations")]
public sealed class SqlServerMigrationLedgerTests(SqlServerFixture fixture)
{
    private const string SampleChecksum =
        "0000000000000000000000000000000000000000000000000000000000000000";

    [Fact]
    public async Task Should_CreateLedgerAndReadEmpty_When_NoMigrationsApplied()
    {
        await using var connection = await ResetAsync();
        var ledger = new SqlServerMigrationLedger();

        await ledger.EnsureCreatedAsync(connection, TestContext.Current.CancellationToken);

        Assert.Empty(await ledger.GetAppliedAsync(connection, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_NotThrow_When_EnsureCreatedCalledTwice()
    {
        await using var connection = await ResetAsync();
        var ledger = new SqlServerMigrationLedger();

        await ledger.EnsureCreatedAsync(connection, TestContext.Current.CancellationToken);
        await ledger.EnsureCreatedAsync(connection, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Should_RecordAppliedMigrationsAndReadThemBackOrderedByVersion()
    {
        await using var connection = await ResetAsync();
        var ledger = new SqlServerMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, TestContext.Current.CancellationToken);
        var second = new AppliedMigration(20260712150000, "second", SampleChecksum, new DateTime(2026, 7, 12, 15, 0, 0), 12);
        var first = new AppliedMigration(20260712143000, "first", SampleChecksum, new DateTime(2026, 7, 12, 14, 30, 0), 7);
        await ledger.RecordAppliedAsync(connection, null, second, TestContext.Current.CancellationToken);
        await ledger.RecordAppliedAsync(connection, null, first, TestContext.Current.CancellationToken);

        var applied = await ledger.GetAppliedAsync(connection, TestContext.Current.CancellationToken);

        Assert.Equal([first, second], applied);
    }

    [Fact]
    public async Task Should_RemoveOnlyTheNamedMigration_When_RemoveCalled()
    {
        await using var connection = await ResetAsync();
        var ledger = new SqlServerMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, TestContext.Current.CancellationToken);
        var first = new AppliedMigration(20260712143000, "first", SampleChecksum, new DateTime(2026, 7, 12, 14, 30, 0), 7);
        var second = new AppliedMigration(20260712150000, "second", SampleChecksum, new DateTime(2026, 7, 12, 15, 0, 0), 12);
        await ledger.RecordAppliedAsync(connection, null, first, TestContext.Current.CancellationToken);
        await ledger.RecordAppliedAsync(connection, null, second, TestContext.Current.CancellationToken);

        await ledger.RemoveAsync(connection, null, second.Version, TestContext.Current.CancellationToken);

        Assert.Equal([first], await ledger.GetAppliedAsync(connection, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_LeaveNoRow_When_TransactionRecordingAMigrationIsRolledBack()
    {
        await using var connection = await ResetAsync();
        var ledger = new SqlServerMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, TestContext.Current.CancellationToken);
        var migration = new AppliedMigration(20260712143000, "first", SampleChecksum, new DateTime(2026, 7, 12, 14, 30, 0), 7);

        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            await ledger.RecordAppliedAsync(connection, transaction, migration, TestContext.Current.CancellationToken);
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }

        Assert.Empty(await ledger.GetAppliedAsync(connection, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_ReadEmpty_When_TheLedgerTableDoesNotExist()
    {
        await using var connection = await ResetAsync();

        Assert.Empty(await new SqlServerMigrationLedger().GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReadBackTheUtcTimeToTheMicrosecond_When_AMigrationIsRecorded()
    {
        await using var connection = await ResetAsync();
        var ledger = new SqlServerMigrationLedger();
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
        var ledger = new SqlServerMigrationLedger();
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
    public async Task Should_Throw_When_TheLoginCannotReadTheLedger()
    {
        await using var connection = await ResetAsync();
        var ledger = new SqlServerMigrationLedger();
        await ledger.EnsureCreatedAsync(connection, Token);
        await ledger.RecordAppliedAsync(
            connection, null, new AppliedMigration(20260712143000, "first", SampleChecksum, DateTime.UnixEpoch, 7), Token);
        await using (var command = connection.CreateCommand())
        {
            // A login with no user in the database connects as guest, which has no permission on the ledger.
            command.CommandText =
                """
                IF SUSER_ID(N'sqlbound_no_ledger') IS NULL
                CREATE LOGIN sqlbound_no_ledger WITH PASSWORD = N'NoLedger!2026', CHECK_POLICY = OFF;
                """;
            await command.ExecuteNonQueryAsync(Token);
        }

        var builder = new SqlConnectionStringBuilder(fixture.GetConnectionString())
        {
            UserID = "sqlbound_no_ledger",
            Password = "NoLedger!2026",
            InitialCatalog = connection.Database,
        };
        await using var restricted = new SqlConnection(builder.ConnectionString);
        await restricted.OpenAsync(Token);

        await Assert.ThrowsAsync<SqlException>(() => ledger.GetAppliedAsync(restricted, Token));
    }

    [Fact]
    public async Task Should_WaitForTheLock_When_AnotherConnectionHoldsIt()
    {
        await using var first = await fixture.OpenConnectionAsync();
        await using var second = await fixture.OpenConnectionAsync();
        var ledger = new SqlServerMigrationLedger();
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
        var ledger = new SqlServerMigrationLedger();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var held = await ledger.AcquireLockAsync(first, Token);
        try
        {
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));

            // SqlClient reports a cancelled command as a SqlException, "Operation cancelled by user".
            await Assert.ThrowsAsync<SqlException>(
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

    private async Task<SqlConnection> ResetAsync()
    {
        var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE IF EXISTS dbo._sqlbound_migrations;";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return connection;
    }
}
