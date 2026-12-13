using System.Data.Common;

namespace SqlBound.Migrations;

/// <summary>
/// The per-provider migration history table (<c>_sqlbound_migrations</c>): the durable record of
/// which migrations have been applied. Implementations own only the SQL — they never open or close
/// the connection. The write methods take the migration's transaction, when it runs in one, so the
/// ledger row commits atomically with the migration's own script; the read methods run outside any
/// transaction.
/// </summary>
public interface IMigrationLedger
{
    /// <summary>
    /// Whether the provider applies schema changes within a transaction. When <see langword="false"/>,
    /// <c>migrate run</c> applies each migration without wrapping it in a transaction, because the
    /// provider commits DDL implicitly (as MySQL does) — so a mid-migration failure cannot be
    /// rolled back. <see langword="true"/> for SQL Server, PostgreSQL, and SQLite.
    /// </summary>
    bool SupportsTransactionalDdl { get; }

    /// <summary>
    /// Whether a command's <see cref="DbCommand.CommandTimeout"/> limits how long it runs.
    /// <see langword="true"/> for SQL Server, PostgreSQL, and MySQL, where the runner sets no
    /// timeout on a script by default; <see langword="false"/> for SQLite, where it bounds only the
    /// wait for another connection's lock, so the runner leaves the connection's own timeout.
    /// </summary>
    bool CommandTimeoutLimitsExecution { get; }

    /// <summary>
    /// Takes the database's migration lock where the provider has one, waiting while another
    /// connection holds it, so concurrent runs and reverts take turns instead of applying a
    /// migration twice. The session holds the lock: disposing the result releases it, and so does
    /// the end of the session, so a run that crashes does not leave the database locked. A pooled
    /// connection's session outlives its disposal until the pool reuses or closes it, so dispose the
    /// result before the connection. The wait has no timeout; cancel the token to stop waiting. A provider with no such lock, as SQLite,
    /// returns at once and documents what protects it instead.
    /// </summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>The held lock; dispose it to release the lock.</returns>
    /// <exception cref="MigrationLockException">The lock cannot be taken.</exception>
    Task<IAsyncDisposable> AcquireLockAsync(DbConnection connection, CancellationToken cancellationToken);

    /// <summary>Creates the ledger table if it does not already exist. Idempotent.</summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task EnsureCreatedAsync(DbConnection connection, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the applied migrations from the ledger, ordered ascending by version. Reads only: when
    /// the ledger table does not exist, it returns empty rather than creating the table, so a
    /// read-only login can report status. A table that exists but that the login cannot read is an
    /// error, not an empty ledger.
    /// </summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The applied migrations; empty when none have been applied or the table does not exist.</returns>
    Task<IReadOnlyList<AppliedMigration>> GetAppliedAsync(DbConnection connection, CancellationToken cancellationToken);

    /// <summary>Records a migration as applied, on the given transaction.</summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="transaction">The transaction the migration's up-script is running on, or <see langword="null"/>.</param>
    /// <param name="migration">The migration to record.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task RecordAppliedAsync(
        DbConnection connection, DbTransaction? transaction, AppliedMigration migration, CancellationToken cancellationToken);

    /// <summary>Removes a migration's row from the ledger, on the given transaction.</summary>
    /// <param name="connection">An open connection to the target database.</param>
    /// <param name="transaction">The transaction the migration's down-script is running on, or <see langword="null"/>.</param>
    /// <param name="version">The version of the migration to remove.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task RemoveAsync(
        DbConnection connection, DbTransaction? transaction, long version, CancellationToken cancellationToken);
}
