using System.Data.Common;
using Microsoft.Data.Sqlite;
using SqlBound.Migrations;

namespace SqlBound.Sqlite;

/// <summary>
/// The SQLite implementation of <see cref="IMigrationLedger"/>. The ledger lives in the
/// <c>_sqlbound_migrations</c> table. SQLite has no date/time type, so <c>applied_on_utc</c> is
/// stored as ISO-8601 text; Microsoft.Data.Sqlite round-trips it through <see cref="DateTime"/>.
/// SQLite applies DDL within a transaction, so migrations are transactional.
/// </summary>
public sealed class SqliteMigrationLedger : IMigrationLedger
{
    private const string TableName = "_sqlbound_migrations";

    /// <inheritdoc />
    public bool SupportsTransactionalDdl => true;

    /// <inheritdoc />
    /// <remarks>Microsoft.Data.Sqlite's timeout bounds only the wait for a busy or locked database.</remarks>
    public bool CommandTimeoutLimitsExecution => false;

    /// <inheritdoc />
    /// <remarks>
    /// Takes no lock: SQLite has none a connection can hold across transactions. Each migration's
    /// transaction takes the database's write lock as it begins, so two runs still take turns per
    /// migration, and the ledger's version key refuses a second row: the run that loses fails and
    /// rolls back instead of applying the migration twice. A migration that opts out of its
    /// transaction has no such protection.
    /// </remarks>
    public Task<IAsyncDisposable> AcquireLockAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        _ = AsSqliteConnection(connection);
        return Task.FromResult<IAsyncDisposable>(NoLock.Instance);
    }

    /// <inheritdoc />
    public async Task EnsureCreatedAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = AsSqliteConnection(connection).CreateCommand();
        command.CommandText =
            $"""
            CREATE TABLE IF NOT EXISTS {TableName} (
                version INTEGER NOT NULL PRIMARY KEY,
                name TEXT NOT NULL,
                checksum TEXT NOT NULL,
                applied_on_utc TEXT NOT NULL,
                execution_ms INTEGER NOT NULL);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AppliedMigration>> GetAppliedAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(connection, cancellationToken).ConfigureAwait(false))
        {
            return [];
        }

        await using var command = AsSqliteConnection(connection).CreateCommand();
        command.CommandText =
            $"SELECT version, name, checksum, applied_on_utc, execution_ms FROM {TableName} ORDER BY version;";

        var applied = new List<AppliedMigration>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            applied.Add(new AppliedMigration(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetDateTime(3),
                reader.GetInt64(4)));
        }

        return applied;
    }

    /// <inheritdoc />
    public async Task RecordAppliedAsync(
        DbConnection connection, DbTransaction? transaction, AppliedMigration migration, CancellationToken cancellationToken)
    {
        await using var command = AsSqliteConnection(connection).CreateCommand();
        command.Transaction = (SqliteTransaction?)transaction;
        command.CommandText =
            $"""
            INSERT INTO {TableName} (version, name, checksum, applied_on_utc, execution_ms)
            VALUES (@version, @name, @checksum, @appliedOnUtc, @executionMs);
            """;
        command.Parameters.AddWithValue("@version", migration.Version);
        command.Parameters.AddWithValue("@name", migration.Name);
        command.Parameters.AddWithValue("@checksum", migration.Checksum);
        command.Parameters.AddWithValue("@appliedOnUtc", migration.AppliedOnUtc);
        command.Parameters.AddWithValue("@executionMs", migration.ExecutionMs);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(
        DbConnection connection, DbTransaction? transaction, long version, CancellationToken cancellationToken)
    {
        await using var command = AsSqliteConnection(connection).CreateCommand();
        command.Transaction = (SqliteTransaction?)transaction;
        command.CommandText = $"DELETE FROM {TableName} WHERE version = @version;";
        command.Parameters.AddWithValue("@version", version);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // Checked rather than caught, so a missing table never puts an error inside a caller's transaction.
    private static async Task<bool> TableExistsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = AsSqliteConnection(connection).CreateCommand();
        command.CommandText = $"SELECT COUNT(*) > 0 FROM sqlite_master WHERE type = 'table' AND name = '{TableName}';";
        return Convert.ToBoolean(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class NoLock : IAsyncDisposable
    {
        public static readonly NoLock Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static SqliteConnection AsSqliteConnection(DbConnection connection) =>
        connection as SqliteConnection
        ?? throw new ArgumentException(
            $"The SQLite migration ledger requires a {nameof(SqliteConnection)}.", nameof(connection));
}
