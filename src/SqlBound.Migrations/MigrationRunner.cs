using System.Data.Common;
using System.Diagnostics;

namespace SqlBound.Migrations;

/// <summary>
/// Applies and reverts migrations against a database. The orchestration is provider-neutral — a
/// migration script is executed as an ordinary <see cref="DbCommand"/> and the ledger is written
/// through <see cref="IMigrationLedger"/> — so every provider shares this engine. Where the provider
/// supports transactional DDL (<see cref="IMigrationLedger.SupportsTransactionalDdl"/>), each
/// migration is applied in its own transaction together with its ledger row, and a failure rolls
/// back that one migration and stops, leaving every earlier migration applied. On MySQL, and for a
/// script whose first line is <c>-- sqlbound:no-transaction</c>, there is no transaction: a failure
/// leaves the statements that ran and writes no ledger row. Runs and reverts hold the ledger's
/// migration lock (<see cref="IMigrationLedger.AcquireLockAsync"/>) for their whole duration.
/// </summary>
public static class MigrationRunner
{
    // ADO.NET's "no limit": every provider's CommandTimeout of 0 waits indefinitely.
    private const int NoCommandTimeout = 0;

    // Null keeps the connection's own timeout: on SQLite a timeout of 0 would wait for a lock forever.
    private static int? DefaultCommandTimeout(IMigrationLedger ledger) =>
        ledger.CommandTimeoutLimitsExecution ? NoCommandTimeout : null;

    // With no transaction the script has already taken effect, so cancelling the ledger write would
    // leave it applied but unrecorded; it is written regardless. In a transaction, a cancelled write
    // rolls the script back with it.
    private static CancellationToken WriteToken(DbTransaction? transaction, CancellationToken cancellationToken) =>
        transaction is null ? CancellationToken.None : cancellationToken;

    private static int ToSeconds(TimeSpan commandTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(commandTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(commandTimeout, TimeSpan.FromSeconds(int.MaxValue));
        return (int)Math.Ceiling(commandTimeout.TotalSeconds);
    }

    /// <summary>
    /// Applies every pending migration, in version order. A script runs with no command timeout,
    /// whatever the connection's default, so a long migration is never cut off; where the provider's
    /// timeout bounds only a wait for locks (<see cref="IMigrationLedger.CommandTimeoutLimitsExecution"/>
    /// is <see langword="false"/>, as on SQLite), the connection's own timeout applies.
    /// </summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="ledger">The migration ledger for the target provider.</param>
    /// <param name="migrations">The migrations on disk, as loaded from the directory.</param>
    /// <param name="timeProvider">Supplies the <c>applied_on_utc</c> timestamp.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The migrations applied by this run, in order; empty when already up to date.</returns>
    /// <exception cref="MigrationInconsistencyException">The directory disagrees with the applied history.</exception>
    /// <exception cref="MigrationExecutionException">A migration's up-script failed to execute.</exception>
    /// <exception cref="MigrationLockException">The migration lock cannot be taken.</exception>
    public static Task<IReadOnlyList<AppliedMigration>> RunAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        RunCoreAsync(connection, ledger, migrations, timeProvider, DefaultCommandTimeout(ledger), cancellationToken);

    /// <summary>
    /// Applies every pending migration, in version order, failing a migration whose script runs
    /// longer than <paramref name="commandTimeout"/>.
    /// </summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="ledger">The migration ledger for the target provider.</param>
    /// <param name="migrations">The migrations on disk, as loaded from the directory.</param>
    /// <param name="timeProvider">Supplies the <c>applied_on_utc</c> timestamp.</param>
    /// <param name="commandTimeout">
    /// How long each script may run, rounded up to whole seconds; positive and at most
    /// <see cref="int.MaxValue"/> seconds. Where <see cref="IMigrationLedger.CommandTimeoutLimitsExecution"/>
    /// is <see langword="false"/>, as on SQLite, it bounds only how long a script outside a
    /// transaction waits for locks: a script in a transaction waits for the connection's own
    /// timeout when its transaction begins.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The migrations applied by this run, in order; empty when already up to date.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="commandTimeout"/> is not positive or is too long.</exception>
    /// <exception cref="MigrationInconsistencyException">The directory disagrees with the applied history.</exception>
    /// <exception cref="MigrationExecutionException">A migration's up-script failed to execute or timed out.</exception>
    /// <exception cref="MigrationLockException">The migration lock cannot be taken.</exception>
    public static Task<IReadOnlyList<AppliedMigration>> RunAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        TimeProvider timeProvider,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken) =>
        RunCoreAsync(connection, ledger, migrations, timeProvider, ToSeconds(commandTimeout), cancellationToken);

    private static async Task<IReadOnlyList<AppliedMigration>> RunCoreAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        TimeProvider timeProvider,
        int? commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        // Locked before the ledger is read, so a concurrent run plans from what this one applied.
        var migrationLock = await ledger.AcquireLockAsync(connection, cancellationToken).ConfigureAwait(false);
        var appliedNow = new List<AppliedMigration>();
        try
        {
            await ledger.EnsureCreatedAsync(connection, cancellationToken).ConfigureAwait(false);
            var applied = await ledger.GetAppliedAsync(connection, cancellationToken).ConfigureAwait(false);
            var plan = MigrationPlan.Create(migrations, applied);

            foreach (var migration in plan.Pending)
            {
                var record = await ApplyAsync(
                        connection, ledger, migration, timeProvider, commandTimeoutSeconds, cancellationToken)
                    .ConfigureAwait(false);
                appliedNow.Add(record);
            }
        }
        finally
        {
            await TryReleaseAsync(migrationLock).ConfigureAwait(false);
        }

        return appliedNow;
    }

    /// <summary>
    /// Reverts the most recently applied migration, running its down-script with no command
    /// timeout, whatever the connection's default; where the provider's timeout bounds only a wait
    /// for locks (<see cref="IMigrationLedger.CommandTimeoutLimitsExecution"/> is
    /// <see langword="false"/>, as on SQLite), the connection's own timeout applies.
    /// </summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="ledger">The migration ledger for the target provider.</param>
    /// <param name="migrations">The migrations on disk, as loaded from the directory.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The reverted migration, or <see langword="null"/> when nothing was applied.</returns>
    /// <exception cref="MigrationInconsistencyException">The migration to revert is missing, irreversible, or was edited since it was applied.</exception>
    /// <exception cref="MigrationExecutionException">The down-script failed to execute.</exception>
    /// <exception cref="MigrationLockException">The migration lock cannot be taken.</exception>
    public static Task<Migration?> RevertAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        CancellationToken cancellationToken) =>
        RevertCoreAsync(connection, ledger, migrations, DefaultCommandTimeout(ledger), cancellationToken);

    /// <summary>
    /// Reverts the most recently applied migration, failing if its down-script runs longer than
    /// <paramref name="commandTimeout"/>.
    /// </summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="ledger">The migration ledger for the target provider.</param>
    /// <param name="migrations">The migrations on disk, as loaded from the directory.</param>
    /// <param name="commandTimeout">
    /// How long the down-script may run, rounded up to whole seconds; positive and at most
    /// <see cref="int.MaxValue"/> seconds. Where <see cref="IMigrationLedger.CommandTimeoutLimitsExecution"/>
    /// is <see langword="false"/>, as on SQLite, it bounds only how long a down-script outside a
    /// transaction waits for locks: one in a transaction waits for the connection's own timeout
    /// when its transaction begins.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The reverted migration, or <see langword="null"/> when nothing was applied.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="commandTimeout"/> is not positive or is too long.</exception>
    /// <exception cref="MigrationInconsistencyException">The migration to revert is missing, irreversible, or was edited since it was applied.</exception>
    /// <exception cref="MigrationExecutionException">The down-script failed to execute or timed out.</exception>
    /// <exception cref="MigrationLockException">The migration lock cannot be taken.</exception>
    public static Task<Migration?> RevertAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken) =>
        RevertCoreAsync(connection, ledger, migrations, ToSeconds(commandTimeout), cancellationToken);

    private static async Task<Migration?> RevertCoreAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        int? commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        // Locked before the ledger is read, so a concurrent run or revert cannot change it meanwhile.
        var migrationLock = await ledger.AcquireLockAsync(connection, cancellationToken).ConfigureAwait(false);
        try
        {
            return await RevertLockedAsync(connection, ledger, migrations, commandTimeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await TryReleaseAsync(migrationLock).ConfigureAwait(false);
        }
    }

    private static async Task<Migration?> RevertLockedAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        int? commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        // No EnsureCreated: with no ledger table nothing is applied, so there is nothing to revert.
        var applied = await ledger.GetAppliedAsync(connection, cancellationToken).ConfigureAwait(false);
        var target = MigrationReverter.Plan(migrations, applied);
        if (target is null)
        {
            return null;
        }

        // MigrationReverter.Plan guarantees a reversible target, so DownScript is non-null here.
        var downScript = target.DownScript!;
        DbTransaction? transaction = null;
        try
        {
            // Inside the try: on SQLite, beginning the transaction is what waits for the write lock.
            transaction = await BeginTransactionAsync(connection, ledger, downScript, cancellationToken).ConfigureAwait(false);
            await ExecuteScriptAsync(
                connection, transaction, downScript, commandTimeoutSeconds, cancellationToken).ConfigureAwait(false);
            await ledger.RemoveAsync(connection, transaction, target.Version, WriteToken(transaction, cancellationToken))
                .ConfigureAwait(false);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return target;
        }
        catch (DbException exception)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);

            throw new MigrationExecutionException(target.Version, target.Name, exception);
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Reports each migration's state relative to the ledger, without changing anything: when the
    /// ledger table does not exist, every migration on disk is pending, and the table is not created.
    /// </summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="ledger">The migration ledger for the target provider.</param>
    /// <param name="migrations">The migrations on disk, as loaded from the directory.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>One status per migration known to disk or the ledger, ascending by version.</returns>
    public static async Task<IReadOnlyList<MigrationStatus>> StatusAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        IReadOnlyList<Migration> migrations,
        CancellationToken cancellationToken)
    {
        var applied = await ledger.GetAppliedAsync(connection, cancellationToken).ConfigureAwait(false);
        return MigrationStatusReport.Build(migrations, applied);
    }

    private static async Task<AppliedMigration> ApplyAsync(
        DbConnection connection,
        IMigrationLedger ledger,
        Migration migration,
        TimeProvider timeProvider,
        int? commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        DbTransaction? transaction = null;
        try
        {
            // Inside the try: on SQLite, beginning the transaction is what waits for the write lock.
            transaction = await BeginTransactionAsync(connection, ledger, migration.UpScript, cancellationToken)
                .ConfigureAwait(false);
            var stopwatch = Stopwatch.StartNew();
            await ExecuteScriptAsync(
                connection, transaction, migration.UpScript, commandTimeoutSeconds, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            var record = new AppliedMigration(
                migration.Version,
                migration.Name,
                migration.Checksum,
                timeProvider.GetUtcNow().UtcDateTime,
                stopwatch.ElapsedMilliseconds);
            await ledger.RecordAppliedAsync(connection, transaction, record, WriteToken(transaction, cancellationToken))
                .ConfigureAwait(false);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return record;
        }
        catch (DbException exception)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);

            throw new MigrationExecutionException(migration.Version, migration.Name, exception);
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<DbTransaction?> BeginTransactionAsync(
        DbConnection connection, IMigrationLedger ledger, string script, CancellationToken cancellationToken) =>
        ledger.SupportsTransactionalDdl && !MigrationScript.OptsOutOfTransaction(script)
            ? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

    // Best effort: a release fails only when the session is gone, which releases the lock anyway, and
    // its failure must neither replace the error that ended the run nor fail a run that committed.
    private static async Task TryReleaseAsync(IAsyncDisposable migrationLock)
    {
        try
        {
            await migrationLock.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // The connection is broken; the server released the session's lock with it.
        }
    }

    // Best effort: an error that ends the session (a severity-20 error, a terminated backend) leaves
    // nothing to roll back, and the rollback's own failure must not replace the script's error. Not
    // cancellable, so a cancelled run still rolls back what it can.
    private static async Task TryRollbackAsync(DbTransaction? transaction)
    {
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // The server has already ended the transaction with the session.
        }
    }

    private static async Task ExecuteScriptAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string script,
        int? commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = script;
        if (commandTimeoutSeconds is { } seconds)
        {
            command.CommandTimeout = seconds;
        }
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
