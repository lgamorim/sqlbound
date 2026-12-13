namespace SqlBound.Migrations;

/// <summary>
/// A parsed migration file name of the form <c>{version}_{name}.up.sql</c> or
/// <c>{version}_{name}.down.sql</c>, where <c>version</c> is a 14-digit UTC timestamp
/// (<c>yyyyMMddHHmmss</c>, as ADR 0006 specifies; the fixed length gives each version one spelling) and
/// <c>name</c> is the migration's slug: characters of <c>[A-Za-z0-9_]</c>, as ADR 0006 specifies,
/// and 1 to <see cref="Migration.MaxNameLength"/> of them, so it fits every ledger's name column.
/// </summary>
internal readonly record struct MigrationFileName(long Version, string Name, MigrationDirection Direction)
{
    private const string UpSuffix = ".up.sql";
    private const string DownSuffix = ".down.sql";

    /// <summary>The number of digits in a version: <c>yyyyMMddHHmmss</c>.</summary>
    public const int VersionLength = 14;

    /// <summary>Whether <paramref name="name"/> is 1 to <see cref="Migration.MaxNameLength"/> characters of <c>[A-Za-z0-9_]</c>.</summary>
    public static bool IsValidName(string name) =>
        name.Length is > 0 and <= Migration.MaxNameLength
        && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    /// <summary>
    /// Whether a file name claims to be a migration (ends in <c>.up.sql</c>/<c>.down.sql</c>),
    /// regardless of whether its version and name are well-formed. Lets the pairing logic tell an
    /// unrelated file it should ignore from a malformed migration it should reject.
    /// </summary>
    public static bool HasMigrationSuffix(string fileName) =>
        fileName.EndsWith(UpSuffix, StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(DownSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool TryParse(string fileName, out MigrationFileName result)
    {
        result = default;

        MigrationDirection direction;
        string stem;
        if (fileName.EndsWith(UpSuffix, StringComparison.OrdinalIgnoreCase))
        {
            direction = MigrationDirection.Up;
            stem = fileName[..^UpSuffix.Length];
        }
        else if (fileName.EndsWith(DownSuffix, StringComparison.OrdinalIgnoreCase))
        {
            direction = MigrationDirection.Down;
            stem = fileName[..^DownSuffix.Length];
        }
        else
        {
            return false;
        }

        var separator = stem.IndexOf('_');
        if (separator <= 0 || separator == stem.Length - 1)
        {
            return false;
        }

        var versionText = stem[..separator];
        if (versionText.Length != VersionLength
            || !versionText.All(char.IsAsciiDigit)
            || !long.TryParse(versionText, out var version))
        {
            return false;
        }

        var name = stem[(separator + 1)..];
        if (!IsValidName(name))
        {
            return false;
        }

        result = new MigrationFileName(version, name, direction);
        return true;
    }
}
