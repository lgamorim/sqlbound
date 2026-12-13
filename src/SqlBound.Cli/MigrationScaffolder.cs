using System.Globalization;
using System.Text;
using SqlBound.Migrations;

namespace SqlBound.Cli;

/// <summary>
/// Creates the file pair for <c>migrate add</c>: a <c>{version}_{name}.up.sql</c> forward script
/// and, unless the migration is irreversible, its <c>.down.sql</c> rollback. The version is the
/// current UTC time as <c>yyyyMMddHHmmss</c> (see ADR 0006), or the second after the newest
/// migration in the directory when that one is as new or newer, so two migrations added in one
/// second never share a version and a new migration always sorts last. <see cref="TimeProvider"/>
/// supplies the time so the scaffolding is deterministic under test.
/// </summary>
internal static class MigrationScaffolder
{
    public static IReadOnlyList<string> Create(
        string migrationsDirectory, string name, bool reversible, TimeProvider timeProvider)
    {
        var slug = Slugify(name);
        if (slug.Length == 0)
        {
            throw new ArgumentException(
                $"'{name}' has no letters or digits to form a migration name.", nameof(name));
        }

        Directory.CreateDirectory(migrationsDirectory);

        var version = ChooseVersion(migrationsDirectory, timeProvider.GetUtcNow().UtcDateTime);

        var created = new List<string>(2);
        created.Add(WriteScript(migrationsDirectory, version, slug, "up", "the forward SQL for this migration"));
        if (reversible)
        {
            created.Add(WriteScript(migrationsDirectory, version, slug, "down", "the SQL that reverses this migration"));
        }

        return created;
    }

    private const string VersionFormat = "yyyyMMddHHmmss";

    // The current second, unless a migration in the directory has that version or a later one:
    // then the second after the newest, so the new migration sorts last. Versions are compared as
    // numbers, since loading accepts any 14 digits, valid time or not; only file names are read, so a
    // directory that does not load still gets a fresh version.
    private static long ChooseVersion(string migrationsDirectory, DateTime now)
    {
        var version = ToVersion(now);
        var newest = Directory.EnumerateFiles(migrationsDirectory)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Select(fileName => (FileName: fileName, Version: VersionOf(fileName)))
            .Where(file => file.Version is not null)
            .OrderByDescending(file => file.Version)
            .FirstOrDefault(); // A default, with no version, when the directory holds none.
        if (newest.Version is not { } newestVersion || newestVersion < version)
        {
            return version;
        }

        if (!DateTime.TryParseExact(
                newestVersion.ToString(CultureInfo.InvariantCulture),
                VersionFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var newestTime)
            || newestTime == DateTime.MaxValue.AddTicks(-(DateTime.MaxValue.Ticks % TimeSpan.TicksPerSecond)))
        {
            throw new InvalidOperationException(
                $"cannot choose a version after '{newest.FileName}': its version is not a UTC timestamp "
                + $"({VersionFormat}) that a later second can follow. Rename it to an earlier timestamp.");
        }

        return ToVersion(newestTime.AddSeconds(1));
    }

    private static long ToVersion(DateTime time) =>
        long.Parse(time.ToString(VersionFormat, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static long? VersionOf(string fileName) =>
        (fileName.EndsWith(".up.sql", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".down.sql", StringComparison.OrdinalIgnoreCase))
        && fileName.IndexOf('_', StringComparison.Ordinal) == VersionFormat.Length
        && fileName[..VersionFormat.Length].All(char.IsAsciiDigit)
            ? long.Parse(fileName[..VersionFormat.Length], CultureInfo.InvariantCulture)
            : null;

    internal static string Slugify(string name)
    {
        var builder = new StringBuilder(name.Length);
        var pendingSeparator = false;
        foreach (var character in name)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                if (pendingSeparator)
                {
                    builder.Append('_');
                    pendingSeparator = false;
                }

                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length > 0)
            {
                pendingSeparator = true;
            }
        }

        return builder.Length <= Migration.MaxNameLength
            ? builder.ToString()
            : builder.ToString(0, Migration.MaxNameLength).TrimEnd('_');
    }

    private static string WriteScript(
        string migrationsDirectory, long version, string slug, string direction, string guidance)
    {
        var path = Path.Combine(migrationsDirectory, $"{version}_{slug}.{direction}.sql");
        if (File.Exists(path))
        {
            // Only two migrate adds racing in one directory get here: the version follows every file
            // the directory held when it was chosen.
            throw new InvalidOperationException($"'{path}' already exists; try again.");
        }

        File.WriteAllText(
            path,
            $"""
            -- Migration: {version}_{slug} ({direction})
            -- Write {guidance} below.

            """);
        return path;
    }
}
