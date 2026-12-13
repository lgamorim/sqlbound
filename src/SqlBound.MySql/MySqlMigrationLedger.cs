using System.Data.Common;
using MySqlConnector;
using SqlBound.Migrations;

namespace SqlBound.MySql;

/// <summary>
/// The MySQL implementation of <see cref="IMigrationLedger"/>. The ledger lives in the
/// <c>_sqlbound_migrations</c> table. MySQL commits DDL implicitly (see ADR 0007), so
/// <see cref="SupportsTransactionalDdl"/> is <see langword="false"/> and <c>migrate run</c> applies
/// each migration without a transaction.
/// </summary>
public sealed class MySqlMigrationLedger : IMigrationLedger
{
    private const string TableName = "_sqlbound_migrations";

    // GET_LOCK waits up to this many seconds: a year, as MariaDB does not take MySQL's -1 for "forever".
    private const int LockWaitSeconds = 31_536_000;

    /// <inheritdoc />
    public bool SupportsTransactionalDdl => false;

    /// <inheritdoc />
    public bool CommandTimeoutLimitsExecution => true;

    /// <inheritdoc />
    /// <remarks>A <c>GET_LOCK</c> user lock, named for the current database.</remarks>
    public async Task<IAsyncDisposable> AcquireLockAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var mySqlConnection = AsMySqlConnection(connection);

        // GET_LOCK names are server-wide and at most 64 characters, so the name carries a hash of
        // the current database: 21 + 40 characters. It is read once, so the lock is released by the
        // same name even if a script runs USE.
        string lockName;
        await using (var nameCommand = mySqlConnection.CreateCommand())
        {
            nameCommand.CommandText = "SELECT CONCAT('_sqlbound_migrations.', SHA1(DATABASE()));";
            lockName = await nameCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string
                ?? throw new MigrationLockException(
                    "Could not take the migration lock: the connection selects no database.");
        }

        await using var command = mySqlConnection.CreateCommand();
        command.CommandText = "SELECT GET_LOCK(@name, @timeout);";
        command.CommandTimeout = 0; // Wait as long as the holder needs; the token cancels.
        command.Parameters.AddWithValue("@name", lockName);
        command.Parameters.AddWithValue("@timeout", LockWaitSeconds);
        var granted = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        // 1 means granted; 0 means the year-long wait ran out, and NULL an error.
        return granted is not (null or DBNull) && Convert.ToInt64(granted, System.Globalization.CultureInfo.InvariantCulture) == 1
            ? new UserLock(mySqlConnection, lockName)
            : throw new MigrationLockException($"Could not take the migration lock: GET_LOCK returned {(granted is null or DBNull ? "NULL" : granted)}.");
    }

    /// <inheritdoc />
    public async Task EnsureCreatedAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = AsMySqlConnection(connection).CreateCommand();
        command.CommandText =
            $"""
            CREATE TABLE IF NOT EXISTS {TableName} (
                version BIGINT NOT NULL PRIMARY KEY,
                name VARCHAR(200) NOT NULL,
                checksum VARCHAR(64) NOT NULL,
                applied_on_utc DATETIME(6) NOT NULL,
                execution_ms BIGINT NOT NULL);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AppliedMigration>> GetAppliedAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = AsMySqlConnection(connection).CreateCommand();
        command.CommandText =
            $"SELECT version, name, checksum, applied_on_utc, execution_ms FROM {TableName} ORDER BY version;";

        DbDataReader reader;
        try
        {
            reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (MySqlException exception) when (exception.ErrorCode == MySqlErrorCode.NoSuchTable)
        {
            // Only "no such table" means no ledger. information_schema would also hide a table the
            // user has no privilege on, and DATABASE() is NULL with no database selected; both must
            // fail rather than report nothing applied.
            return [];
        }

        var applied = new List<AppliedMigration>();
        await using var _ = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            applied.Add(new AppliedMigration(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                // DATETIME has no zone and the ledger stores UTC; the connection's DateTimeKind
                // option would otherwise tag it Local and shift it on normalization.
                DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
                reader.GetInt64(4)));
        }

        return applied;
    }

    /// <inheritdoc />
    public async Task RecordAppliedAsync(
        DbConnection connection, DbTransaction? transaction, AppliedMigration migration, CancellationToken cancellationToken)
    {
        await using var command = AsMySqlConnection(connection).CreateCommand();
        command.Transaction = (MySqlTransaction?)transaction;
        command.CommandText =
            $"""
            INSERT INTO {TableName} (version, name, checksum, applied_on_utc, execution_ms)
            VALUES (@version, @name, @checksum, @appliedOnUtc, @executionMs);
            """;
        command.Parameters.AddWithValue("@version", migration.Version);
        command.Parameters.AddWithValue("@name", migration.Name);
        command.Parameters.AddWithValue("@checksum", migration.Checksum);
        // Unspecified: DATETIME has no zone, and a connection with DateTimeKind=Local rejects a Utc value.
        command.Parameters.AddWithValue(
            "@appliedOnUtc", DateTime.SpecifyKind(migration.AppliedOnUtc, DateTimeKind.Unspecified));
        command.Parameters.AddWithValue("@executionMs", migration.ExecutionMs);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(
        DbConnection connection, DbTransaction? transaction, long version, CancellationToken cancellationToken)
    {
        await using var command = AsMySqlConnection(connection).CreateCommand();
        command.Transaction = (MySqlTransaction?)transaction;
        command.CommandText = $"DELETE FROM {TableName} WHERE version = @version;";
        command.Parameters.AddWithValue("@version", version);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class UserLock(MySqlConnection connection, string lockName) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DO RELEASE_LOCK(@name);";
            command.Parameters.AddWithValue("@name", lockName);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
    }

    private static MySqlConnection AsMySqlConnection(DbConnection connection) =>
        connection as MySqlConnection
        ?? throw new ArgumentException(
            $"The MySQL migration ledger requires a {nameof(MySqlConnection)}.", nameof(connection));
}
