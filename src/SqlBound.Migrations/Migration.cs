namespace SqlBound.Migrations;

/// <summary>
/// A migration loaded from disk: its version and name, the forward script and its checksum, and
/// the rollback script when the migration is reversible.
/// </summary>
/// <param name="Version">The migration's timestamp version (<c>yyyyMMddHHmmss</c>).</param>
/// <param name="Name">The migration's name slug: 1 to <see cref="MaxNameLength"/> characters of
/// <c>[A-Za-z0-9_]</c>, which every provider's ledger can store.</param>
/// <param name="UpScript">The forward script that <c>migrate run</c> applies.</param>
/// <param name="DownScript">
/// The rollback script, or <see langword="null"/> when the migration has none. A script holding only
/// comments and whitespace, as <c>migrate add</c> writes it, leaves the migration irreversible; see
/// <see cref="IsReversible"/> for what counts as a comment.
/// </param>
/// <param name="Checksum">The SHA-256 checksum of the up-script, as stored in the ledger.</param>
public sealed record Migration(long Version, string Name, string UpScript, string? DownScript, string Checksum)
{
    // Checked here, not only when loading a directory, so a migration built in code cannot apply its
    // script and then fail to be recorded because the ledger cannot store its name.
    private readonly string _name = ValidName(Name);

    /// <summary>The longest name a migration can have: the length of the ledgers' name columns.</summary>
    public const int MaxNameLength = 200;

    /// <summary>
    /// The migration's name slug: 1 to <see cref="MaxNameLength"/> characters of
    /// <c>[A-Za-z0-9_]</c>, which every provider's ledger can store.
    /// </summary>
    /// <exception cref="ArgumentNullException">The name is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name is empty, longer than <see cref="MaxNameLength"/> characters, or has another character.</exception>
    public string Name
    {
        get => _name;
        init => _name = ValidName(value);
    }

    /// <summary>
    /// Whether the migration ships a rollback script with SQL in it, beyond comments and whitespace,
    /// and can therefore be reverted. Comments are <c>--</c> and <c>#</c> line comments and
    /// <c>/* */</c> block comments, a block comment ending at its first <c>*/</c> as on SQLite and
    /// MySQL. A nested block comment, which SQL Server and PostgreSQL allow, therefore reads as SQL
    /// from its first <c>*/</c> on: a down script holding only one counts as reversible. MySQL and
    /// MariaDB executable comments (<c>/*! */</c>, <c>/*M! */</c>) count as SQL.
    /// </summary>
    public bool IsReversible => DownScript is not null && MigrationScript.HasSql(DownScript);

    private static string ValidName(string name)
    {
        ArgumentNullException.ThrowIfNull(name, nameof(Name));
        return MigrationFileName.IsValidName(name)
            ? name
            : throw new ArgumentException(
                $"'{name}' is not a valid migration name; expected 1 to {MaxNameLength} characters of [A-Za-z0-9_].",
                nameof(Name));
    }
}
