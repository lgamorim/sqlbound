using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using SqlBound.Migrations;
using SqlBound.MySql;
using SqlBound.Npgsql;
using SqlBound.Sqlite;
using SqlBound.SqlServer;

namespace SqlBound.Cli;

/// <summary>
/// Resolves the per-provider services the connected commands need: the ADO.NET connection, the
/// migration ledger, and the database administrator. Connection creation covers every provider (the
/// drivers ship in the CLI); the ledger and administrator are wired provider by provider as M15
/// lands them, with a clear error for any not yet supported.
/// </summary>
internal static class ProviderServices
{
    public static DbConnection CreateConnection(DatabaseTarget target) => target.Provider switch
    {
        DatabaseProviders.Sqlite => new SqliteConnection(target.ConnectionString),
        DatabaseProviders.Postgres => new NpgsqlConnection(target.ConnectionString),
        DatabaseProviders.MySql => new MySqlConnection(target.ConnectionString),
        _ => new SqlConnection(target.ConnectionString),
    };

    public static IMigrationLedger Ledger(string provider) => provider switch
    {
        DatabaseProviders.SqlServer => new SqlServerMigrationLedger(),
        DatabaseProviders.Sqlite => new SqliteMigrationLedger(),
        DatabaseProviders.Postgres => new NpgsqlMigrationLedger(),
        DatabaseProviders.MySql => new MySqlMigrationLedger(),
        _ => throw Unsupported(provider),
    };

    public static IDatabaseAdmin DatabaseAdmin(string provider) => provider switch
    {
        DatabaseProviders.SqlServer => new SqlServerDatabaseAdmin(),
        DatabaseProviders.Sqlite => new SqliteDatabaseAdmin(),
        DatabaseProviders.Postgres => new NpgsqlDatabaseAdmin(),
        DatabaseProviders.MySql => new MySqlDatabaseAdmin(),
        _ => throw Unsupported(provider),
    };

    /// <summary>
    /// Names the database a target points at, and the server it is on, for a confirmation prompt.
    /// Credentials are left out. A SQLite target is named by the full path of its file.
    /// </summary>
    public static string Describe(DatabaseTarget target)
    {
        switch (target.Provider)
        {
            case DatabaseProviders.Sqlite:
                var dataSource = new SqliteConnectionStringBuilder(target.ConnectionString).DataSource;
                // SQLite reads only a lower-case "file:" as a URI; any other spelling is a path.
                var file = dataSource.StartsWith("file:", StringComparison.Ordinal)
                    || dataSource.StartsWith("|DataDirectory|", StringComparison.OrdinalIgnoreCase)
                    || dataSource == ":memory:"
                    ? dataSource
                    : Path.GetFullPath(dataSource);
                return $"sqlite database file '{file}'";
            case DatabaseProviders.Postgres:
                var postgres = new NpgsqlConnectionStringBuilder(target.ConnectionString);
                return $"postgres database '{postgres.Database}' on '{postgres.Host}:{postgres.Port}'";
            case DatabaseProviders.MySql:
                var mySql = new MySqlConnectionStringBuilder(target.ConnectionString);
                return $"mysql database '{mySql.Database}' on '{mySql.Server}:{mySql.Port}'";
            default:
                var sqlServer = new SqlConnectionStringBuilder(target.ConnectionString);
                return $"sqlserver database '{sqlServer.InitialCatalog}' on '{sqlServer.DataSource}'";
        }
    }

    private static NotSupportedException Unsupported(string provider) =>
        new($"the '{provider}' provider is not supported yet.");
}
