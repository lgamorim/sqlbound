using System.Data.Common;
using Microsoft.Data.Sqlite;
using SqlBound.Migrations;

namespace SqlBound.Sqlite.IntegrationTests;

/// <summary>
/// End-to-end run and revert against SQLite through <see cref="MigrationRunner"/>, proving the
/// provider-neutral engine drives the SQLite ledger and transactional DDL correctly.
/// </summary>
public sealed class SqliteMigrationRunnerTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sqlbound-runner-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    [Fact]
    public async Task Should_ApplyThenRevertMigration()
    {
        await using var connection = await OpenAsync();
        var ledger = new SqliteMigrationLedger();
        var migrations = new[]
        {
            new Migration(20260712100000, "create_widgets",
                "CREATE TABLE widgets (id INTEGER PRIMARY KEY);", "DROP TABLE widgets;", "aaa"),
        };

        var applied = await MigrationRunner.RunAsync(connection, ledger, migrations, TimeProvider.System, Token);

        Assert.Single(applied);
        Assert.True(await TableExistsAsync(connection, "widgets"));

        var reverted = await MigrationRunner.RevertAsync(connection, ledger, migrations, Token);

        Assert.Equal(20260712100000, reverted!.Version);
        Assert.False(await TableExistsAsync(connection, "widgets"));
        Assert.Empty(await ledger.GetAppliedAsync(connection, Token));
    }

    [Theory]
    [InlineData("-- sqlbound:no-transaction\nVACUUM;")]
    [InlineData("-- sqlbound:no-transaction\r\nVACUUM;")]
    [InlineData("  -- sqlbound:no-transaction  \nVACUUM;")]
    public async Task Should_RunTheScriptOutsideATransaction_When_ItOptsOut(string script)
    {
        await using var connection = await OpenAsync();
        var migration = new Migration(20260712100000, "vacuum", script, null, "vacuum".PadRight(64, '0'));

        var applied = await MigrationRunner.RunAsync(
            connection, new SqliteMigrationLedger(), [migration], TimeProvider.System, Token);

        Assert.Single(applied);
    }

    [Fact]
    public async Task Should_FailAfterTheConnectionsTimeout_When_AnotherConnectionHoldsTheWriteLock()
    {
        await using (var setup = await OpenAsync())
        {
            await new SqliteMigrationLedger().EnsureCreatedAsync(setup, Token);
        }

        // Opened before the lock holder, so it is disposed after the lock is released: a run still
        // waiting for the lock then finishes, and a failure here cannot hang the test host.
        var builder = new SqliteConnectionStringBuilder { DataSource = _path, DefaultTimeout = 1 };
        await using var connection = new SqliteConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);
        await using var holder = await OpenAsync();
        await using var writeLock = holder.BeginTransaction(); // Takes SQLite's write lock.
        var migration = new Migration(
            20260712100000, "blocked", "-- sqlbound:no-transaction\nCREATE TABLE blocked (id int);", null, Checksum("b"));

        // On the thread pool: Microsoft.Data.Sqlite's async methods run synchronously, so a run that
        // never gave up would otherwise block this thread, and the lock holder with it, forever.
        await Assert.ThrowsAsync<MigrationExecutionException>(
            () => Task.Run(
                    () => MigrationRunner.RunAsync(connection, new SqliteMigrationLedger(), [migration], TimeProvider.System, Token),
                    Token)
                .WaitAsync(TimeSpan.FromSeconds(15), Token));
    }

    [Fact]
    public async Task Should_FailAfterTheGivenTimeout_When_AnotherConnectionHoldsTheWriteLock()
    {
        await using (var setup = await OpenAsync())
        {
            await new SqliteMigrationLedger().EnsureCreatedAsync(setup, Token);
        }

        // Opened before the lock holder, so it is disposed after the lock is released: a run still
        // waiting for the lock then finishes, and a failure here cannot hang the test host.
        await using var connection = await OpenAsync();
        await using var holder = await OpenAsync();
        await using var writeLock = holder.BeginTransaction(); // Takes SQLite's write lock.
        var migration = new Migration(
            20260712100000, "blocked", "-- sqlbound:no-transaction\nCREATE TABLE blocked (id int);", null, Checksum("b"));

        // On the thread pool, as above.
        await Assert.ThrowsAsync<MigrationExecutionException>(
            () => Task.Run(
                    () => MigrationRunner.RunAsync(
                        connection, new SqliteMigrationLedger(), [migration], TimeProvider.System, TimeSpan.FromSeconds(1), Token),
                    Token)
                .WaitAsync(TimeSpan.FromSeconds(15), Token));
    }

    [Fact]
    public async Task Should_RecordTheMigration_When_TheRunIsCancelledAfterAScriptOutsideATransaction()
    {
        await using var connection = await OpenAsync();
        using var cancellation = new CancellationTokenSource();
        var ledger = new TestLedger(new SqliteMigrationLedger()) { BeforeWrite = cancellation.Cancel };
        var migration = new Migration(
            20260712100000, "notx", "-- sqlbound:no-transaction\nCREATE TABLE notx (id int);", null, Checksum("n"));

        await MigrationRunner.RunAsync(connection, ledger, [migration], TimeProvider.System, cancellation.Token);

        Assert.Single(await new SqliteMigrationLedger().GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_RemoveTheLedgerRow_When_TheRevertIsCancelledAfterAScriptOutsideATransaction()
    {
        await using var connection = await OpenAsync();
        var migration = new Migration(
            20260712100000, "notx", "CREATE TABLE notx (id int);", "-- sqlbound:no-transaction\nDROP TABLE notx;", Checksum("n"));
        await MigrationRunner.RunAsync(connection, new SqliteMigrationLedger(), [migration], TimeProvider.System, Token);
        using var cancellation = new CancellationTokenSource();
        var ledger = new TestLedger(new SqliteMigrationLedger()) { BeforeWrite = cancellation.Cancel };

        await MigrationRunner.RevertAsync(connection, ledger, [migration], cancellation.Token);

        Assert.Empty(await new SqliteMigrationLedger().GetAppliedAsync(connection, Token));
    }

    [Fact]
    public async Task Should_ReportTheRun_When_ReleasingTheLockFailsAfterItSucceeded()
    {
        await using var connection = await OpenAsync();
        var ledger = new TestLedger(new SqliteMigrationLedger()) { FailRelease = true };
        var migration = new Migration(20260712100000, "create", "CREATE TABLE created (id int);", null, Checksum("c"));

        var applied = await MigrationRunner.RunAsync(connection, ledger, [migration], TimeProvider.System, Token);

        Assert.Single(applied);
    }

    [Fact]
    public async Task Should_FailTheMigration_When_ItsTransactionCannotTakeTheWriteLock()
    {
        await using (var setup = await OpenAsync())
        {
            await new SqliteMigrationLedger().EnsureCreatedAsync(setup, Token);
        }

        // Opened before the lock holder, as in the tests above.
        var builder = new SqliteConnectionStringBuilder { DataSource = _path, DefaultTimeout = 1 };
        await using var connection = new SqliteConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);
        await using var holder = await OpenAsync();
        await using var writeLock = holder.BeginTransaction(); // Takes SQLite's write lock.
        var migration = new Migration(20260712100000, "blocked", "CREATE TABLE blocked (id int);", null, Checksum("b"));

        await Assert.ThrowsAsync<MigrationExecutionException>(
            () => Task.Run(
                    () => MigrationRunner.RunAsync(connection, new SqliteMigrationLedger(), [migration], TimeProvider.System, Token),
                    Token)
                .WaitAsync(TimeSpan.FromSeconds(15), Token));
    }

    [Fact]
    public async Task Should_FailTheRevert_When_ItsTransactionCannotTakeTheWriteLock()
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = _path, DefaultTimeout = 1 };
        await using var connection = new SqliteConnection(builder.ConnectionString);
        await connection.OpenAsync(Token);
        var migration = new Migration(
            20260712100000, "blocked", "CREATE TABLE blocked (id int);", "DROP TABLE blocked;", Checksum("b"));
        await MigrationRunner.RunAsync(connection, new SqliteMigrationLedger(), [migration], TimeProvider.System, Token);
        await using var holder = await OpenAsync();
        await using var writeLock = holder.BeginTransaction(); // Takes SQLite's write lock.

        await Assert.ThrowsAsync<MigrationExecutionException>(
            () => Task.Run(
                    () => MigrationRunner.RevertAsync(connection, new SqliteMigrationLedger(), [migration], Token), Token)
                .WaitAsync(TimeSpan.FromSeconds(15), Token));
    }

    [Fact]
    public async Task Should_ReportOutOfOrder_When_APendingMigrationIsOlderThanAnAppliedOne()
    {
        await using var connection = await OpenAsync();
        var first = new Migration(20260712100000, "first", "CREATE TABLE first (id int);", null, Checksum("1"));
        var late = new Migration(20260712110000, "late", "CREATE TABLE late (id int);", null, Checksum("2"));
        var third = new Migration(20260712120000, "third", "CREATE TABLE third (id int);", null, Checksum("3"));
        var fourth = new Migration(20260712130000, "fourth", "CREATE TABLE fourth (id int);", null, Checksum("4"));
        await MigrationRunner.RunAsync(connection, new SqliteMigrationLedger(), [first, third], TimeProvider.System, Token);

        var report = await MigrationRunner.StatusAsync(connection, new SqliteMigrationLedger(), [first, late, third, fourth], Token);

        Assert.Equal(
            [MigrationState.Applied, MigrationState.OutOfOrder, MigrationState.Applied, MigrationState.Pending],
            report.Select(status => status.State));
    }

    [Fact]
    public async Task Should_RefuseTheRevert_When_TheDownScriptHasOnlyComments()
    {
        await using var connection = await OpenAsync();
        var migration = new Migration(
            20260712100000, "create", "CREATE TABLE created (id int);",
            "-- Migration: 20260712100000_create (down)\n-- Write the SQL that reverses this migration below.\n",
            Checksum("c"));
        await MigrationRunner.RunAsync(connection, new SqliteMigrationLedger(), [migration], TimeProvider.System, Token);

        var exception = await Assert.ThrowsAsync<MigrationInconsistencyException>(
            () => MigrationRunner.RevertAsync(connection, new SqliteMigrationLedger(), [migration], Token));

        Assert.Contains("down script has no SQL", exception.Message);
        Assert.Single(await new SqliteMigrationLedger().GetAppliedAsync(connection, Token));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path }.ConnectionString);
        await connection.OpenAsync(Token);
        return connection;
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = @name;";
        command.Parameters.AddWithValue("@name", table);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Token)) > 0;
    }

    private static string Checksum(string seed) => seed.PadRight(64, '0');

    /// <summary>Wraps a real ledger to cancel the run as it writes, or to fail releasing the lock.</summary>
    private sealed class TestLedger(IMigrationLedger inner) : IMigrationLedger
    {
        public Action? BeforeWrite { get; init; }

        public bool FailRelease { get; init; }

        public bool SupportsTransactionalDdl => inner.SupportsTransactionalDdl;

        public bool CommandTimeoutLimitsExecution => inner.CommandTimeoutLimitsExecution;

        public async Task<IAsyncDisposable> AcquireLockAsync(DbConnection connection, CancellationToken cancellationToken)
        {
            var held = await inner.AcquireLockAsync(connection, cancellationToken);
            return FailRelease ? new FailingRelease() : held;
        }

        public Task EnsureCreatedAsync(DbConnection connection, CancellationToken cancellationToken) =>
            inner.EnsureCreatedAsync(connection, cancellationToken);

        public Task<IReadOnlyList<AppliedMigration>> GetAppliedAsync(DbConnection connection, CancellationToken cancellationToken) =>
            inner.GetAppliedAsync(connection, cancellationToken);

        public Task RecordAppliedAsync(
            DbConnection connection, DbTransaction? transaction, AppliedMigration migration, CancellationToken cancellationToken)
        {
            BeforeWrite?.Invoke();
            return inner.RecordAppliedAsync(connection, transaction, migration, cancellationToken);
        }

        public Task RemoveAsync(
            DbConnection connection, DbTransaction? transaction, long version, CancellationToken cancellationToken)
        {
            BeforeWrite?.Invoke();
            return inner.RemoveAsync(connection, transaction, version, cancellationToken);
        }

        private sealed class FailingRelease : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => throw new InvalidOperationException("The connection is broken.");
        }
    }
}
