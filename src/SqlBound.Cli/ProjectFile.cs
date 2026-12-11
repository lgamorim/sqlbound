namespace SqlBound.Cli;

/// <summary>
/// Turns <c>prepare</c>'s <c>--project</c> value into the one project file to prepare: a
/// <c>.csproj</c> path, or a directory (the current one by default) holding exactly one. Snapshots
/// land beside that file, where the build's <c>.sqlbound/</c> wiring reads them, so a project that
/// shares its folder with another is refused: both builds would read the one folder, and
/// preparing either would prune the other's snapshots.
/// </summary>
internal static class ProjectFile
{
    private const string Extension = ".csproj";

    /// <exception cref="ArgumentException">The value names no single project file.</exception>
    public static string Resolve(string? value, string currentDirectory)
    {
        var path = Path.GetFullPath(value ?? ".", currentDirectory);
        if (File.Exists(path))
        {
            if (!path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"'{path}' is not a {Extension} file; pass --project a {Extension} or the directory holding one.");
            }

            var directory = Path.GetDirectoryName(path)!; // An existing file always has a directory.
            var others = Directory.GetFiles(directory, "*" + Extension)
                .Where(other => !string.Equals(other, path, StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Order(StringComparer.Ordinal)
                .ToList();
            return others.Count == 0
                ? path
                : throw new ArgumentException(
                    $"'{path}' shares its folder with {string.Join(", ", others)}; both builds read the one " +
                    ".sqlbound/ folder there, so preparing either would prune the other's snapshots. Give each project its own folder.");
        }

        if (!Directory.Exists(path))
        {
            throw new ArgumentException($"'{path}' does not exist.");
        }

        var projects = Directory.GetFiles(path, "*" + Extension);
        return projects.Length switch
        {
            1 => projects[0],
            0 => throw new ArgumentException($"'{path}' has no {Extension} file; pass --project the project to prepare."),
            _ => throw new ArgumentException(
                $"'{path}' has several project files ({string.Join(", ", projects.Select(Path.GetFileName).Order(StringComparer.Ordinal))}); " +
                $"pass --project the {Extension} to prepare."),
        };
    }
}
