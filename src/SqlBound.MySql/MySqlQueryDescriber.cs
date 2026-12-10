using System.Data;
using System.Data.Common;
using global::MySqlConnector;
using SqlBound.Introspection;

namespace SqlBound.MySql;

/// <summary>
/// Describes a command text against a live MySQL database without letting it change data.
/// MySqlConnector exposes a statement's column metadata only by <em>executing</em> it, so the
/// describer splits the text into statements, validates each with <c>COM_STMT_PREPARE</c>
/// (<c>MySqlCommand.PrepareAsync</c>), and executes only the first one that can return rows
/// (<c>SELECT</c>, <c>WITH … SELECT</c>, <c>TABLE</c>, <c>VALUES</c>, <c>CALL</c>, <c>SHOW</c>,
/// <c>DESCRIBE</c>, <c>EXPLAIN</c>; see <see cref="MySqlStatementClassifier"/>), alone and with every
/// parameter NULL. That statement runs inside a read-only transaction that is always rolled back,
/// so a write it attempts fails; the validation runs before the transaction starts, because MySQL
/// refuses to prepare a data-changing statement inside one. Data-changing and DDL statements, and
/// <c>SELECT … INTO</c>, are described as producing no result set and are never executed. One gap
/// remains: a called procedure that ends the transaction itself (with <c>COMMIT</c>,
/// <c>ROLLBACK</c>, <c>START TRANSACTION</c>, or any statement that commits implicitly, such as
/// DDL, <c>GRANT</c>, <c>ANALYZE TABLE</c> or <c>FLUSH</c>) runs its later writes for real. Per ADR
/// 0001 this round-trip belongs exclusively to the CLI <c>prepare</c> step (or the opt-in MSBuild
/// task) — it must never run inside the Roslyn analyzer or at application runtime. Unlike the
/// other three providers, MySQL has no server-side way to discover a statement's parameter names
/// or types: <see cref="MySqlParameterScanner"/> finds the names by scanning the command text, and
/// every parameter's <see cref="DescribedParameter.ClrTypeText"/> is <see langword="null"/> — MySQL
/// simply echoes back whatever type the caller declares, so there is nothing genuine to report.
/// </summary>
public sealed class MySqlQueryDescriber : IQueryDescriber
{
    /// <summary>Describes <paramref name="commandText"/>'s result columns and parameters.</summary>
    /// <param name="connection">An open <see cref="MySqlConnection"/> to the database to describe against.</param>
    /// <param name="commandText">The command text to describe.</param>
    /// <param name="cancellationToken">Cancels the describe round-trip.</param>
    /// <exception cref="ArgumentException"><paramref name="connection"/> is not a <see cref="MySqlConnection"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="connection"/> already has a transaction in progress, which the describe's own
    /// read-only transaction cannot nest inside.
    /// </exception>
    /// <exception cref="SqlBoundDescribeException">
    /// MySQL could not describe the command; the text holds no statement; the statement it would have
    /// to run writes; a described type has no SqlBound-supported mapping; or the connection string
    /// sets <c>IgnorePrepare=true</c>, which would skip the validation of statements that are not executed.
    /// </exception>
    public async Task<QueryDescription> DescribeAsync(
        DbConnection connection, string commandText, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandText);
        if (connection is not MySqlConnection mySqlConnection)
        {
            throw new ArgumentException(
                $"MySqlQueryDescriber requires a {typeof(MySqlConnection)}, but received a {connection.GetType()}.",
                nameof(connection));
        }

        if (new MySqlConnectionStringBuilder(mySqlConnection.ConnectionString).IgnorePrepare)
        {
            throw new SqlBoundDescribeException(
                "MySQL describe requires IgnorePrepare=false in the connection string: it validates the statements it does not run by preparing them.",
                commandText);
        }

        var statements = MySqlStatementClassifier.Split(commandText);
        if (statements.Count == 0)
        {
            throw new SqlBoundDescribeException("The command text holds no SQL statement.", commandText);
        }

        try
        {
            var target = await ValidateStatementsAsync(mySqlConnection, statements, cancellationToken).ConfigureAwait(false);
            await BeginReadOnlyTransactionAsync(mySqlConnection, cancellationToken).ConfigureAwait(false);
            try
            {
                IReadOnlyList<DescribedColumn> columns = target is { } describable
                    ? await DescribeColumnsAsync(mySqlConnection, describable, commandText, cancellationToken).ConfigureAwait(false)
                    : [];
                var parameters = MySqlParameterScanner.ExtractNames(commandText)
                    .Select(name => new DescribedParameter(name, string.Empty, ClrTypeText: null))
                    .ToList();
                return new QueryDescription(columns, parameters);
            }
            finally
            {
                // Always undo: nothing the describe ran may outlive it.
                await ExecuteAsync(mySqlConnection, "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (MySqlException exception)
        {
            throw new SqlBoundDescribeException(
                $"MySQL could not describe the command: {exception.Message}", commandText, exception);
        }
    }

    /// <summary>
    /// Starts the read-only transaction with SQL rather than <c>BeginTransaction</c>, for two
    /// reasons. <c>SET TRANSACTION</c> fails while any transaction is in progress, including one
    /// begun with SQL or under <c>autocommit=0</c> that MySqlConnector cannot see, so the caller's
    /// work is never committed implicitly. And it applies to the next transaction only, so the
    /// session's own characteristics, such as its isolation level, are left untouched.
    /// </summary>
    private static async Task BeginReadOnlyTransactionAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(connection, "SET TRANSACTION READ ONLY", cancellationToken).ConfigureAwait(false);
        }
        catch (MySqlException exception) when (exception.ErrorCode == MySqlErrorCode.CannotChangeTransactionIsolation)
        {
            throw new InvalidOperationException(
                "MySqlQueryDescriber cannot describe on a connection with a transaction in progress: "
                + "its own read-only transaction would commit the caller's work.",
                exception);
        }

        await ExecuteAsync(connection, "START TRANSACTION READ ONLY", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Prepares every statement, which validates it without running it, and returns the first
    /// describable one: its result set is the one a reader of the whole text would see first.
    /// This runs before the read-only transaction starts, because MySQL refuses even to prepare a
    /// data-changing statement inside one.
    /// </summary>
    private static async Task<DescribableStatement?> ValidateStatementsAsync(
        MySqlConnection connection, IReadOnlyList<string> statements, CancellationToken cancellationToken)
    {
        DescribableStatement? target = null;
        foreach (var statement in statements)
        {
            var command = CreateCommand(connection, statement);
            await using (command.ConfigureAwait(false))
            {
                await command.PrepareAsync(cancellationToken).ConfigureAwait(false);
            }

            target ??= MySqlStatementClassifier.Classify(statement);
        }

        return target;
    }

    private static async Task<IReadOnlyList<DescribedColumn>> DescribeColumnsAsync(
        MySqlConnection connection, DescribableStatement target, string commandText, CancellationToken cancellationToken)
    {
        var command = CreateCommand(connection, target.Text);
        await using (command.ConfigureAwait(false))
        {
            await command.PrepareAsync(cancellationToken).ConfigureAwait(false);
            return await ExecuteForColumnsAsync(command, target.IsProcedureCall, commandText, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static MySqlCommand CreateCommand(MySqlConnection connection, string text)
    {
        var command = connection.CreateCommand();
        command.CommandText = text;
        foreach (var name in MySqlParameterScanner.ExtractNames(text))
        {
            // The declared type is never used for anything - MySQL's SchemaOnly describe resolves
            // real result-column types regardless of it, and there is no server-side parameter
            // type inference to feed it into.
            command.Parameters.Add(new MySqlParameter($"@{name}", MySqlDbType.VarChar));
        }

        return command;
    }

    private static async Task<IReadOnlyList<DescribedColumn>> ExecuteForColumnsAsync(
        MySqlCommand command, bool isProcedureCall, string commandText, CancellationToken cancellationToken)
    {
        IReadOnlyList<DescribedColumn>? columns = null;
        try
        {
            var reader = await command.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var schema = await reader.GetColumnSchemaAsync(cancellationToken).ConfigureAwait(false);
                columns = MapColumns(schema, commandText);
            }

            return columns;
        }
        catch (MySqlException exception) when (exception.ErrorCode == MySqlErrorCode.CannotExecuteInReadOnlyTransaction)
        {
            if (columns is not null)
            {
                // The write came after the first result set, which is already described.
                return columns;
            }

            if (isProcedureCall)
            {
                // A procedure that writes before returning anything: it may return no rows at all,
                // as most writing procedures do, and nothing more can be learned without running it.
                return [];
            }

            throw new SqlBoundDescribeException(
                "MySQL can describe this statement only by running it, and it writes, so prepare will not run it "
                + $"(MySQL error {(int)exception.ErrorCode}: {exception.Message})",
                commandText,
                exception);
        }
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static IReadOnlyList<DescribedColumn> MapColumns(
        IReadOnlyList<DbColumn> schema, string commandText)
    {
        var columns = new List<DescribedColumn>(schema.Count);
        for (var ordinal = 0; ordinal < schema.Count; ordinal++)
        {
            var column = schema[ordinal];
            var name = column.ColumnName;
            var dataTypeName = column.DataTypeName ?? string.Empty;
            if (!MySqlTypeMap.TryMap(dataTypeName, out var clrTypeText))
            {
                throw new SqlBoundDescribeException(
                    $"Column '{name}' has type '{dataTypeName}', which SqlBound cannot materialize.",
                    commandText);
            }

            // A column with no server-reported nullability defaults to nullable - the safe
            // direction - the same convention the other providers use.
            columns.Add(new DescribedColumn(ordinal, name, dataTypeName, clrTypeText, column.AllowDBNull ?? true));
        }

        return columns;
    }
}
