using Microsoft.Data.SqlClient;
using SqlBound.Migrations;

namespace SqlBound.SqlServer;

/// <summary>
/// Creates and drops the database named by a connection string's <c>Initial Catalog</c>, connecting
/// to <c>master</c> to do so. Both operations are idempotent, and a create that races another create
/// of the same database succeeds. Both guard against a connection string that names no database,
/// names a system database, or names one longer than SQL Server allows. The target name is bracketed
/// with <c>QUOTENAME</c> server-side, so it can never be interpreted as SQL. Drop forces out open
/// connections by setting <c>SINGLE_USER</c> first, and sets <c>MULTI_USER</c> back if the
/// <c>DROP</c> fails with an error (a timeout or cancellation during the <c>DROP</c> itself can still
/// leave it <c>SINGLE_USER</c>); on Azure SQL Database, which has no <c>SINGLE_USER</c>, it drops
/// directly.
/// </summary>
public sealed class SqlServerDatabaseAdmin : IDatabaseAdmin
{
    // A database name is a sysname (128 characters), and QUOTENAME returns NULL past that. CREATE
    // DATABASE with no file names also derives the log file's name by appending a suffix, which
    // caps the name it can create at 123 characters.
    private const int MaxNameLength = 128;
    private const int MaxCreatableNameLength = 123;
    private const int AzureSqlDatabaseEdition = 5;
    private static readonly string[] SystemDatabases = ["master", "model", "msdb", "tempdb"];

    /// <inheritdoc />
    public async Task<string> CreateAsync(string connectionString, CancellationToken cancellationToken)
    {
        try
        {
            return await CreateAgainstMasterAsync(connectionString, cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException)
        {
            // Concurrent creates of one database all pass the DB_ID check, and the losers' CREATE
            // DATABASE fails: mostly with a broken connection ("A severe error occurred"), which no
            // CATCH block sees, and sometimes with 1801. The database then exists, so the create
            // has done what it was asked.
            var database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
            if (!await ExistsAsync(connectionString, database, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }

            return database;
        }
    }

    private static Task<string> CreateAgainstMasterAsync(string connectionString, CancellationToken cancellationToken) =>
        ExecuteAgainstMasterAsync(
            connectionString,
            MaxCreatableNameLength,
            """
            IF DB_ID(@name) IS NULL
            BEGIN
                DECLARE @quoted nvarchar(258) = QUOTENAME(@name);
                BEGIN TRY
                    EXEC(N'CREATE DATABASE ' + @quoted);
                END TRY
                BEGIN CATCH
                    -- 1801: another session created it after the DB_ID check.
                    IF ERROR_NUMBER() <> 1801 THROW;
                END CATCH
            END
            """,
            cancellationToken);

    /// <inheritdoc />
    public Task<string> DropAsync(string connectionString, CancellationToken cancellationToken) =>
        ExecuteAgainstMasterAsync(
            connectionString,
            MaxNameLength,
            $"""
            IF DB_ID(@name) IS NOT NULL
            BEGIN
                DECLARE @quoted nvarchar(258) = QUOTENAME(@name);
                IF CONVERT(int, SERVERPROPERTY('EngineEdition')) = {AzureSqlDatabaseEdition}
                    EXEC(N'DROP DATABASE ' + @quoted);
                ELSE
                BEGIN
                    EXEC(N'ALTER DATABASE ' + @quoted + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE');
                    BEGIN TRY
                        EXEC(N'DROP DATABASE ' + @quoted);
                    END TRY
                    BEGIN CATCH
                        IF DB_ID(@name) IS NOT NULL
                            EXEC(N'ALTER DATABASE ' + @quoted + N' SET MULTI_USER WITH ROLLBACK IMMEDIATE');
                        THROW;
                    END CATCH
                END
            END
            """,
            cancellationToken);

    private static async Task<bool> ExistsAsync(
        string connectionString, string database, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(MasterConnectionString(connectionString));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name);";
        command.Parameters.AddWithValue("@name", database);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not (null or DBNull);
    }

    private static string MasterConnectionString(string connectionString) =>
        new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString;

    private static async Task<string> ExecuteAgainstMasterAsync(
        string connectionString, int maxNameLength, string commandText, CancellationToken cancellationToken)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var database = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(database))
        {
            throw new ArgumentException(
                "The connection string names no database (set Initial Catalog / Database).", nameof(connectionString));
        }

        if (SystemDatabases.Contains(database, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Refusing to operate on the system database '{database}'.", nameof(connectionString));
        }

        if (database.Length > maxNameLength)
        {
            throw new ArgumentException(
                $"The database name is {database.Length} characters long; this operation allows at most {maxNameLength}.",
                nameof(connectionString));
        }

        await using var connection = new SqlConnection(MasterConnectionString(connectionString));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = commandText;
        command.Parameters.AddWithValue("@name", database);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return database;
    }
}
