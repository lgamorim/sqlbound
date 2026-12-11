using System.Collections.ObjectModel;
using System.Data;

namespace SqlBound;

/// <summary>
/// An immutable, named set of SQL parameter values. Null values are normalized to
/// <see cref="DBNull"/> so callers can bind them to an ADO.NET parameter without a
/// separate null check. A null from <see cref="Null{T}"/> also carries the
/// <see cref="DbType"/> of its type, which a plain null cannot.
/// </summary>
public sealed class SqlParameters
{
    // Markers that prefix a parameter name in SQL text; "id" and "@id" name the same parameter.
    private static readonly char[] NameMarkers = ['@', ':', '$', '?'];

    private readonly ReadOnlyCollection<KeyValuePair<string, object>> _items;
    private readonly DbType?[] _dbTypes;

    /// <summary>
    /// Initializes a new instance with the given named parameter values. Names must be
    /// non-empty and unique, ignoring case and a leading <c>@</c>, <c>:</c>, <c>$</c> or
    /// <c>?</c> marker, since <c>id</c>, <c>@id</c> and <c>ID</c> name the same parameter in SQL.
    /// </summary>
    /// <param name="parameters">The parameters, as name and value pairs. A value may be
    /// <see langword="null"/>, or a typed null from <see cref="Null{T}"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// A parameter name is null, empty, whitespace, only a marker, or a duplicate.
    /// </exception>
    public SqlParameters(params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var items = new KeyValuePair<string, object>[parameters.Length];
        var dbTypes = new DbType?[parameters.Length];
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < parameters.Length; i++)
        {
            var (name, value) = parameters[i];

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Parameter name must not be null or whitespace.", nameof(parameters));
            }

            var bareName = Array.IndexOf(NameMarkers, name[0]) >= 0 ? name[1..] : name;
            if (string.IsNullOrWhiteSpace(bareName))
            {
                throw new ArgumentException($"Parameter name '{name}' is only a marker.", nameof(parameters));
            }

            if (!seenNames.Add(bareName))
            {
                throw new ArgumentException($"Duplicate parameter name '{name}'.", nameof(parameters));
            }

            if (value is TypedNull typedNull)
            {
                dbTypes[i] = typedNull.DbType;
                value = null;
            }

            items[i] = new KeyValuePair<string, object>(name, value ?? DBNull.Value);
        }

        _items = Array.AsReadOnly(items);
        _dbTypes = dbTypes;
    }

    /// <summary>
    /// An empty parameter set.
    /// </summary>
    public static SqlParameters Empty { get; } = new();

    /// <summary>
    /// The number of parameters in this set.
    /// </summary>
    public int Count => _items.Count;

    /// <summary>
    /// The parameters, in the order they were given. Values are never null; a null
    /// value provided at construction is normalized to <see cref="DBNull.Value"/>.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, object>> Items => _items;

    /// <summary>
    /// A null parameter value of type <typeparamref name="T"/>. Bound through
    /// <see cref="SqlSession"/>, it reaches the provider as <see cref="DBNull.Value"/> with the
    /// <see cref="DbType"/> of <typeparamref name="T"/>, which some providers need: SQL Server
    /// sends an untyped null as <c>nvarchar</c>, which a <c>varbinary</c> column rejects.
    /// </summary>
    /// <typeparam name="T">
    /// The parameter's type: a numeric type, <see cref="bool"/>, <see cref="string"/>,
    /// <see cref="T:byte[]"/>, <see cref="Guid"/>, <see cref="DateTime"/>,
    /// <see cref="DateTimeOffset"/>, <see cref="TimeSpan"/>, <see cref="DateOnly"/>,
    /// <see cref="TimeOnly"/>, an enum (bound as its underlying type), or a
    /// <see cref="Nullable{T}"/> of one of these.
    /// </typeparam>
    /// <returns>A value to pass in place of <see langword="null"/> when constructing a <see cref="SqlParameters"/>.</returns>
    /// <exception cref="NotSupportedException"><typeparamref name="T"/> has no <see cref="DbType"/>.</exception>
    public static object Null<T>() => new TypedNull(DbTypeOf(typeof(T)));

    /// <summary>The <see cref="DbType"/> a typed null at <paramref name="index"/> carries, if any.</summary>
    internal DbType? DbTypeAt(int index) => _dbTypes[index];

    private static DbType DbTypeOf(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum)
        {
            type = Enum.GetUnderlyingType(type);
        }

        return type switch
        {
            _ when type == typeof(bool) => DbType.Boolean,
            _ when type == typeof(byte) => DbType.Byte,
            _ when type == typeof(sbyte) => DbType.SByte,
            _ when type == typeof(short) => DbType.Int16,
            _ when type == typeof(ushort) => DbType.UInt16,
            _ when type == typeof(int) => DbType.Int32,
            _ when type == typeof(uint) => DbType.UInt32,
            _ when type == typeof(long) => DbType.Int64,
            _ when type == typeof(ulong) => DbType.UInt64,
            _ when type == typeof(float) => DbType.Single,
            _ when type == typeof(double) => DbType.Double,
            _ when type == typeof(decimal) => DbType.Decimal,
            _ when type == typeof(string) => DbType.String,
            _ when type == typeof(byte[]) => DbType.Binary,
            _ when type == typeof(Guid) => DbType.Guid,
            _ when type == typeof(DateTime) => DbType.DateTime,
            _ when type == typeof(DateTimeOffset) => DbType.DateTimeOffset,
            _ when type == typeof(TimeSpan) => DbType.Time,
            _ when type == typeof(DateOnly) => DbType.Date,
            _ when type == typeof(TimeOnly) => DbType.Time,
            _ => throw new NotSupportedException($"'{type}' has no DbType for a typed null."),
        };
    }

    // What Null<T> returns: a marker the constructor turns into DBNull plus a DbType.
    private sealed record TypedNull(DbType DbType);
}
