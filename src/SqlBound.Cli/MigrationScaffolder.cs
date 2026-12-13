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

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var second = new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        if (NewestVersionTime(migrationsDirectory) is { } newest && newest >= second)
        {
            second = newest.AddSeconds(1);
        }

        var version = long.Parse(second.ToString(VersionFormat, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

        var created = new List<string>(2);
        created.Add(WriteScript(migrationsDirectory, version, slug, "up", "the forward SQL for this migration"));
        if (reversible)
        {
            created.Add(WriteScript(migrationsDirectory, version, slug, "down", "the SQL that reverses this migration"));
        }

        return created;
    }

    private const string VersionFormat = "yyyyMMddHHmmss";

    // The newest version in the directory read as a time. Only file names are read, so a directory
    // that does not load still gets a fresh version; a version that is not a valid time is skipped.
    private static DateTime? NewestVersionTime(string migrationsDirectory) =>
        Directory.EnumerateFiles(migrationsDirectory)
            .Select(Path.GetFileName)
            .Select(fileName => fileName is not null
                && (fileName.EndsWith(".up.sql", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".down.sql", StringComparison.OrdinalIgnoreCase))
                && fileName.IndexOf('_', StringComparison.Ordinal) == VersionFormat.Length
                && DateTime.TryParseExact(
                    fileName[..VersionFormat.Length],
                    VersionFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out var time)
                    ? time
                    : (DateTime?)null)
            .Max();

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
            // Unreachable while the version follows every file in the directory; kept as a guard.
            throw new InvalidOperationException($"'{path}' already exists.");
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
