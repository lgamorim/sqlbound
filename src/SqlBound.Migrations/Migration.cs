namespace SqlBound.Migrations;

/// <summary>
/// A migration loaded from disk: its version and name, the forward script and its checksum, and
/// the rollback script when the migration is reversible.
/// </summary>
/// <param name="Version">The migration's timestamp version (<c>yyyyMMddHHmmss</c>).</param>
/// <param name="Name">The migration's name slug: 1 to 200 characters of <c>[A-Za-z0-9_]</c>, which
/// every provider's ledger can store.</param>
/// <param name="UpScript">The forward script that <c>migrate run</c> applies.</param>
/// <param name="DownScript">The rollback script, or <see langword="null"/> when the migration is irreversible.</param>
/// <param name="Checksum">The SHA-256 checksum of the up-script, as stored in the ledger.</param>
public sealed record Migration(long Version, string Name, string UpScript, string? DownScript, string Checksum)
{
    // Checked here, not only when loading a directory, so a migration built in code cannot apply its
    // script and then fail to be recorded because the ledger cannot store its name.
    private readonly string _name = ValidName(Name);

    /// <summary>
    /// The migration's name slug: 1 to 200 characters of <c>[A-Za-z0-9_]</c>, which every
    /// provider's ledger can store.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty, longer than 200 characters, or has another character.</exception>
    public string Name
    {
        get => _name;
        init => _name = ValidName(value);
    }

    /// <summary>Whether the migration ships a rollback script and can therefore be reverted.</summary>
    public bool IsReversible => DownScript is not null;

    private static string ValidName(string name) =>
        MigrationFileName.IsValidName(name)
            ? name
            : throw new ArgumentException(
                $"'{name}' is not a valid migration name; expected 1 to {MigrationFileName.MaxNameLength} characters of [A-Za-z0-9_].",
                nameof(Name));
}
