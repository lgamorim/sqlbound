using System.Collections.ObjectModel;

namespace SqlBound;

/// <summary>
/// An immutable, named set of SQL parameter values. Null values are normalized to
/// <see cref="DBNull"/> so callers can bind them to an ADO.NET parameter without a
/// separate null check. <see cref="NullBinary"/> is a null that binds as unbounded binary,
/// which a plain null cannot.
/// </summary>
public sealed class SqlParameters
{
    // Markers that prefix a parameter name in SQL text; "id" and "@id" name the same parameter.
    private static readonly char[] NameMarkers = ['@', ':', '$', '?'];

    private readonly ReadOnlyCollection<KeyValuePair<string, object>> _items;
    private readonly bool[] _binaryNulls;

    /// <summary>
    /// Initializes a new instance with the given named parameter values. Names must be
    /// non-empty and unique, ignoring case and a leading <c>@</c>, <c>:</c>, <c>$</c> or
    /// <c>?</c> marker: <c>id</c>, <c>@id</c> and <c>ID</c> count as one name. Most providers
    /// treat them as one parameter; SQLite tells marker and case variants apart, and a set that
    /// relies on that is rejected.
    /// </summary>
    /// <param name="parameters">The parameters, as name and value pairs. A value may be
    /// <see langword="null"/>, or <see cref="NullBinary"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="parameters"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// A parameter name is null, empty, whitespace, only a marker, or a duplicate.
    /// </exception>
    public SqlParameters(params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var items = new KeyValuePair<string, object>[parameters.Length];
        var binaryNulls = new bool[parameters.Length];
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

            if (value is BinaryNull)
            {
                binaryNulls[i] = true;
                value = null;
            }

            items[i] = new KeyValuePair<string, object>(name, value ?? DBNull.Value);
        }

        _items = Array.AsReadOnly(items);
        _binaryNulls = binaryNulls;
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
    /// A null parameter value that <see cref="SqlSession"/> binds as unbounded binary
    /// (<see cref="System.Data.DbType.Binary"/>, size -1) rather than untyped. Pass it in place of
    /// a null <see cref="T:byte[]"/>: SQL Server sends an untyped null as <c>nvarchar</c>, which a
    /// <c>varbinary</c> column rejects. Any other null binds correctly as a plain
    /// <see langword="null"/>, which converts to the column's type.
    /// </summary>
    public static object NullBinary { get; } = new BinaryNull();

    /// <summary>Whether the parameter at <paramref name="index"/> was given <see cref="NullBinary"/>.</summary>
    internal bool IsBinaryNull(int index) => _binaryNulls[index];

    // What NullBinary is: a marker the constructor turns into DBNull bound as binary.
    private sealed class BinaryNull;
}
