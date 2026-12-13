using System.Data.Common;
using SqlBound.Migrations;

namespace SqlBound.Cli;

/// <summary>
/// Shared plumbing for the connected <c>migrate</c> subcommands (<c>run</c>, <c>revert</c>,
/// <c>status</c>): resolve the target, load the migrations directory, open the connection, build the
/// provider's ledger, and invoke the command's action — translating every expected failure into an
/// error message and a non-zero exit code.
/// </summary>
internal static class MigrationCli
{
    /// <param name="connectionValue">The <c>--connection</c> value, or <see langword="null"/> for the environment variable.</param>
    /// <param name="migrationsDirectory">The migrations directory.</param>
    /// <param name="createDatabase">Whether opening may create a missing SQLite file. Only <c>run</c> passes <see langword="true"/>: on a database that does not exist, <c>status</c> and <c>revert</c> have nothing to report or undo.</param>
    /// <param name="action">The command's work, given the open connection, the ledger and the migrations.</param>
    /// <param name="cancellationToken">A token to cancel the command.</param>
    public static async Task<int> ExecuteAsync(
        string? connectionValue,
        string migrationsDirectory,
        bool createDatabase,
        Func<DbConnection, IMigrationLedger, IReadOnlyList<Migration>, Task<int>> action,
        CancellationToken cancellationToken)
    {
        var databaseValue = connectionValue ?? Environment.GetEnvironmentVariable(DatabaseUrl.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(databaseValue))
        {
            Console.Error.WriteLine($"error: set {DatabaseUrl.EnvironmentVariable} or pass --connection.");
            return 1;
        }

        DatabaseTarget target;
        IMigrationLedger ledger;
        try
        {
            target = DatabaseUrl.Resolve(databaseValue);
            ledger = ProviderServices.Ledger(target.Provider);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }

        IReadOnlyList<Migration> migrations;
        try
        {
            migrations = MigrationDirectory.Load(migrationsDirectory);
        }
        catch (Exception exception) when (exception is MigrationFormatException or DirectoryNotFoundException)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }

        var connection = createDatabase
            ? ProviderServices.CreateConnection(target)
            : ProviderServices.CreateConnectionToExisting(target);
        await using (connection.ConfigureAwait(false))
        {
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is DbException or InvalidOperationException)
            {
                Console.Error.WriteLine($"error: cannot connect to the database: {exception.Message}");
                return 1;
            }

            try
            {
                return await action(connection, ledger, migrations).ConfigureAwait(false);
            }
            catch (Exception exception)
                when (exception is MigrationInconsistencyException or MigrationExecutionException or MigrationLockException
                    or DbException)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 1;
            }
        }
    }
}
