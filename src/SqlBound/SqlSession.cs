using System.Data;
using System.Data.Common;

namespace SqlBound;

/// <summary>
/// Executes SQL against an already-open <see cref="DbConnection"/>. SqlSession never opens,
/// closes, or otherwise owns the connection or its lifecycle — that responsibility always
/// stays with the caller, so the same connection (and transaction) can be shared safely with
/// other data-access libraries.
/// </summary>
public sealed class SqlSession
{
    private readonly DbConnection _connection;
    private readonly DbTransaction? _transaction;

    /// <summary>
    /// Initializes a new session over the given connection and, optionally, an existing
    /// transaction to enlist every command in.
    /// </summary>
    /// <param name="connection">The connection to run commands on; the caller opens and closes it.</param>
    /// <param name="transaction">A transaction on <paramref name="connection"/> that every command joins, if any.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    public SqlSession(DbConnection connection, DbTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _connection = connection;
        _transaction = transaction;
    }

    /// <summary>
    /// Executes a non-query statement and returns the number of affected rows.
    /// </summary>
    /// <param name="sql">The statement to execute.</param>
    /// <param name="parameters">The statement's parameters, if any.</param>
    /// <param name="cancellationToken">Cancels the execution.</param>
    /// <returns>The number of rows the statement affected, as the provider reports it.</returns>
    /// <exception cref="ArgumentException"><paramref name="sql"/> is null or whitespace.</exception>
    /// <exception cref="InvalidOperationException">The connection is not open.</exception>
    public async Task<int> RunAsync(
        string sql,
        SqlParameters? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ValidateAndPrepare(sql, cancellationToken);

        var command = CreateCommand(sql, parameters);
        await using (command.ConfigureAwait(false))
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Executes a statement and returns its first column, first row as <typeparamref name="T"/>.
    /// A database null converts to <see langword="default"/> when <typeparamref name="T"/> can
    /// represent it (a reference type or <see cref="Nullable{T}"/>); otherwise it throws.
    /// </summary>
    /// <remarks>
    /// A value of another type converts by fixed rules, the same on every provider, in every culture
    /// and in every time zone. A number converts to any numeric type that holds it exactly, so
    /// <c>2.0</c> reads as an <see cref="int"/> but <c>2.5</c> and an overflow throw; to or from
    /// <see cref="decimal"/>, a <see cref="double"/> or <see cref="float"/> counts as the shortest
    /// digits that print it, so <c>0.1</c> reads as <c>0.1m</c>. A whole number converts to an enum
    /// and, when it is 0 or 1, to <see cref="bool"/>. Text converts, with the invariant culture, to
    /// <see cref="decimal"/> when no digit is lost, <see cref="Guid"/>, <see cref="TimeOnly"/>, and
    /// <see cref="TimeSpan"/> in the constant (<c>"c"</c>) format SQLite writes,
    /// <c>[-][d.]hh:mm[:ss[.fffffff]]</c>. Date text converts only in the ISO 8601 forms providers
    /// write: <c>yyyy-MM-dd</c> to <see cref="DateOnly"/>; that date, optionally followed by a
    /// space or <c>T</c>, a time, a fraction, and <c>Z</c> or an offset (<c>+01:00</c>,
    /// <c>+0100</c> or <c>+01</c>; <c>+01:00</c> or <c>+0100</c> may also follow a space), to
    /// <see cref="DateTime"/>
    /// (as UTC when it has an offset) and, when it has an offset, to <see cref="DateTimeOffset"/>.
    /// Sixteen bytes convert to <see cref="Guid"/>, a midnight
    /// <see cref="DateTime"/> to <see cref="DateOnly"/>, a <see cref="TimeSpan"/> within a day to
    /// <see cref="TimeOnly"/>, and a UTC <see cref="DateTime"/> to <see cref="DateTimeOffset"/>.
    /// Nothing else converts.
    /// </remarks>
    /// <typeparam name="T">The type to read the value as.</typeparam>
    /// <param name="sql">The statement to execute.</param>
    /// <param name="parameters">The statement's parameters, if any.</param>
    /// <param name="cancellationToken">Cancels the execution.</param>
    /// <returns>The first column of the first row, or <see langword="default"/> for no row or a database null.</returns>
    /// <exception cref="ArgumentException"><paramref name="sql"/> is null or whitespace.</exception>
    /// <exception cref="InvalidOperationException">
    /// The connection is not open, the result is a database null and <typeparamref name="T"/>
    /// is a non-nullable value type, or the result cannot be converted to
    /// <typeparamref name="T"/>.
    /// </exception>
    public async Task<T?> FetchScalarAsync<T>(
        string sql,
        SqlParameters? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ValidateAndPrepare(sql, cancellationToken);

        var command = CreateCommand(sql, parameters);
        await using (command.ConfigureAwait(false))
        {
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return ConvertScalar<T>(result);
        }
    }

    private static T? ConvertScalar<T>(object? result)
    {
        if (result is null or DBNull)
        {
            if (default(T) is not null)
            {
                throw new InvalidOperationException(
                    $"The query returned no rows or a NULL value, but '{typeof(T)}' is a non-nullable value type.");
            }

            return default;
        }

        if (result is T typed)
        {
            return typed;
        }

        var targetType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        try
        {
            return (T)ScalarConverter.Convert(result, targetType);
        }
        catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
        {
            throw new InvalidOperationException(
                $"The scalar result of type '{result.GetType()}' cannot be converted to '{typeof(T)}'.", exception);
        }
    }

    private void ValidateAndPrepare(string sql, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureConnectionOpen();
    }

    private void EnsureConnectionOpen()
    {
        // ConnectionState is a flags enum: a provider may report Open together with Fetching.
        if ((_connection.State & ConnectionState.Open) == 0)
        {
            throw new InvalidOperationException(
                $"The connection must be open before executing a command. Current state: {_connection.State}.");
        }
    }

    private DbCommand CreateCommand(string sql, SqlParameters? parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;

        if (parameters is not null)
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                var (name, value) = parameters.Items[i];
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                if (parameters.IsBinaryNull(i))
                {
                    // Unbounded, so ISNULL(@p, Col) cannot truncate the column to 8000 bytes.
                    parameter.DbType = DbType.Binary;
                    parameter.Size = -1;
                }

                command.Parameters.Add(parameter);
            }
        }

        return command;
    }
}
