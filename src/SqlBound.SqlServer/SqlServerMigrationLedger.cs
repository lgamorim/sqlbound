using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using SqlBound.Migrations;

namespace SqlBound.SqlServer;

/// <summary>
/// The SQL Server implementation of <see cref="IMigrationLedger"/>. The ledger lives in
/// <c>dbo._sqlbound_migrations</c> and is created on demand. Reads are ordered by version so the
/// caller sees the applied history in the same order the migrations directory presents it.
/// </summary>
public sealed class SqlServerMigrationLedger : IMigrationLedger
{
    private const string TableName = "_sqlbound_migrations";
    private const int InvalidObjectName = 208;

    /// <inheritdoc />
    public bool SupportsTransactionalDdl => true;

    /// <inheritdoc />
    public bool CommandTimeoutLimitsExecution => true;

    /// <inheritdoc />
    /// <remarks>An exclusive <c>sp_getapplock</c> owned by the session, scoped to the current database.</remarks>
    public async Task<IAsyncDisposable> AcquireLockAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var sqlConnection = AsSqlConnection(connection);
        await using var command = sqlConnection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "sp_getapplock";
        command.CommandTimeout = 0; // Wait as long as the holder needs; the token cancels.
        command.Parameters.Add("@Resource", SqlDbType.NVarChar, 255).Value = TableName;
        command.Parameters.Add("@LockMode", SqlDbType.VarChar, 32).Value = "Exclusive";
        command.Parameters.Add("@LockOwner", SqlDbType.VarChar, 32).Value = "Session";
        command.Parameters.Add("@LockTimeout", SqlDbType.Int).Value = -1;
        var status = command.Parameters.Add("@ReturnValue", SqlDbType.Int);
        status.Direction = ParameterDirection.ReturnValue;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        // 0 and 1 mean granted; a negative status is a timeout, cancellation, deadlock or error.
        // The lock belongs to this database, so it is released there even if a script runs USE.
        return status.Value is int granted and >= 0
            ? new ApplicationLock(sqlConnection, sqlConnection.Database)
            : throw new MigrationLockException(
                $"Could not take the migration lock: sp_getapplock returned {status.Value}.");
    }

    /// <inheritdoc />
    public async Task EnsureCreatedAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = AsSqlConnection(connection).CreateCommand();
        command.CommandText =
            $"""
            IF OBJECT_ID(N'dbo.{TableName}', N'U') IS NULL
            CREATE TABLE dbo.{TableName} (
                version BIGINT NOT NULL CONSTRAINT PK_{TableName} PRIMARY KEY,
                name NVARCHAR(200) NOT NULL,
                checksum CHAR(64) NOT NULL,
                applied_on_utc DATETIME2 NOT NULL,
                execution_ms BIGINT NOT NULL);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AppliedMigration>> GetAppliedAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = AsSqlConnection(connection).CreateCommand();
        command.CommandText =
            $"SELECT version, name, checksum, applied_on_utc, execution_ms FROM dbo.{TableName} ORDER BY version;";

        DbDataReader reader;
        try
        {
            reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException exception) when (exception.Number == InvalidObjectName)
        {
            // Only "invalid object name" means no ledger. OBJECT_ID would also be NULL for a login
            // without permission on the table, which must fail rather than report nothing applied.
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
                reader.GetDateTime(3),
                reader.GetInt64(4)));
        }

        return applied;
    }

    /// <inheritdoc />
    public async Task RecordAppliedAsync(
        DbConnection connection, DbTransaction? transaction, AppliedMigration migration, CancellationToken cancellationToken)
    {
        await using var command = AsSqlConnection(connection).CreateCommand();
        command.Transaction = (SqlTransaction?)transaction;
        command.CommandText =
            $"""
            INSERT INTO dbo.{TableName} (version, name, checksum, applied_on_utc, execution_ms)
            VALUES (@version, @name, @checksum, @appliedOnUtc, @executionMs);
            """;
        command.Parameters.AddWithValue("@version", migration.Version);
        command.Parameters.AddWithValue("@name", migration.Name);
        command.Parameters.AddWithValue("@checksum", migration.Checksum);
        // Typed: AddWithValue infers datetime, which rounds to about 3 ms.
        command.Parameters.Add("@appliedOnUtc", SqlDbType.DateTime2).Value = migration.AppliedOnUtc;
        command.Parameters.AddWithValue("@executionMs", migration.ExecutionMs);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(
        DbConnection connection, DbTransaction? transaction, long version, CancellationToken cancellationToken)
    {
        await using var command = AsSqlConnection(connection).CreateCommand();
        command.Transaction = (SqlTransaction?)transaction;
        command.CommandText = $"DELETE FROM dbo.{TableName} WHERE version = @version;";
        command.Parameters.AddWithValue("@version", version);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class ApplicationLock(SqlConnection connection, string database) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var command = connection.CreateCommand();
            // A system procedure named through a database runs in that database's context.
            command.CommandText =
                $"EXEC {QuoteName(database)}.sys.sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';";
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = TableName;
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        private static string QuoteName(string name) => $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";
    }

    private static SqlConnection AsSqlConnection(DbConnection connection) =>
        connection as SqlConnection
        ?? throw new ArgumentException(
            $"The SQL Server migration ledger requires a {nameof(SqlConnection)}.", nameof(connection));
}
