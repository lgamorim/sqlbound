using System.Text;
using global::Npgsql;
using SqlBound.Migrations;

namespace SqlBound.Npgsql;

/// <summary>
/// The PostgreSQL implementation of <see cref="IDatabaseAdmin"/>. Connects to the maintenance
/// <c>postgres</c> database to create or drop the target named by the connection string's
/// <c>Database</c>. Both operations are idempotent, and a create that races another create of the
/// same database succeeds. Both refuse a connection string that names no database, names a system
/// database, or names one longer than the 63 bytes PostgreSQL keeps of an identifier. Drop uses
/// <c>WITH (FORCE)</c> to evict open connections, which needs PostgreSQL 13 or later.
/// </summary>
public sealed class NpgsqlDatabaseAdmin : IDatabaseAdmin
{
    private const string MaintenanceDatabase = "postgres";
    private const int MaxIdentifierBytes = 63;
    private const string UniqueViolation = "23505";
    private const string DuplicateDatabase = "42P04";
    private static readonly string[] SystemDatabases = ["postgres", "template0", "template1"];

    /// <inheritdoc />
    public async Task<string> CreateAsync(string connectionString, CancellationToken cancellationToken)
    {
        var database = DatabaseOf(connectionString);
        await using var connection = await OpenMaintenanceAsync(connectionString, cancellationToken).ConfigureAwait(false);

        if (await ExistsAsync(connection, database, cancellationToken).ConfigureAwait(false))
        {
            return database;
        }

        try
        {
            await using var create = connection.CreateCommand();
            create.CommandText = $"CREATE DATABASE {Quote(database)};";
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState is UniqueViolation or DuplicateDatabase)
        {
            // Another session created it between the check and the CREATE: the losers of that race
            // fail on pg_database's unique index (or, later, as a duplicate database).
            if (!await ExistsAsync(connection, database, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }
        }

        return database;
    }

    /// <inheritdoc />
    public async Task<string> DropAsync(string connectionString, CancellationToken cancellationToken)
    {
        var database = DatabaseOf(connectionString);
        await using var connection = await OpenMaintenanceAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS {Quote(database)} WITH (FORCE);";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return database;
    }

    private static async Task<bool> ExistsAsync(
        NpgsqlConnection connection, string database, CancellationToken cancellationToken)
    {
        await using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT 1 FROM pg_database WHERE datname = @name;";
        exists.Parameters.AddWithValue("@name", database);
        return await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task<NpgsqlConnection> OpenMaintenanceAsync(
        string connectionString, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = MaintenanceDatabase };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static string DatabaseOf(string connectionString)
    {
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
        if (string.IsNullOrWhiteSpace(database))
        {
            throw new ArgumentException(
                "The connection string names no database (set Database).", nameof(connectionString));
        }

        if (SystemDatabases.Contains(database, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Refusing to operate on the system database '{database}'.", nameof(connectionString));
        }

        // PostgreSQL silently truncates a longer identifier, so the database created or dropped
        // would not be the one the connection string names.
        var bytes = Encoding.UTF8.GetByteCount(database);
        if (bytes > MaxIdentifierBytes)
        {
            throw new ArgumentException(
                $"The database name is {bytes} bytes long in UTF-8; PostgreSQL keeps at most {MaxIdentifierBytes}.",
                nameof(connectionString));
        }

        return database;
    }

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";
}
