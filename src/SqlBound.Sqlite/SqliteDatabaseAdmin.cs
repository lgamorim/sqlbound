using System.Text;
using Microsoft.Data.Sqlite;
using SqlBound.Migrations;

namespace SqlBound.Sqlite;

/// <summary>
/// The SQLite implementation of <see cref="IDatabaseAdmin"/>. SQLite has no server: the "database"
/// is the file named by the connection string's <c>Data Source</c>, resolved the way the driver
/// resolves it (<c>|DataDirectory|</c> and <c>file:</c> URIs included). Creating it opens a
/// connection, which materializes the file. Dropping it deletes the file and any <c>-journal</c>,
/// <c>-wal</c> or <c>-shm</c> file a crashed process may have left beside it, but only when the file
/// is empty or starts with the SQLite header: any other file is refused and kept, while a damaged
/// database can still be dropped. Drop opens a plain path without creating it, and a <c>file:</c>
/// URI exactly as given, so a URI that may create a missing file has drop create an empty one and
/// delete it. Both are idempotent, and both refuse an in-memory database, which has no file. Drop releases the pooled connections of the connection string it is given, and no
/// others: a connection pooled under a different connection string to the same file keeps it open,
/// so on Windows the delete fails, and elsewhere the file is unlinked while that connection goes on
/// using it.
/// </summary>
public sealed class SqliteDatabaseAdmin : IDatabaseAdmin
{
    private const int SqliteCantOpen = 14;
    private const string DataDirectoryMacro = "|DataDirectory|";
    private static readonly byte[] Header = Encoding.ASCII.GetBytes("SQLite format 3\0");

    /// <inheritdoc />
    public async Task<string> CreateAsync(string connectionString, CancellationToken cancellationToken)
    {
        var dataSource = DataSourceOf(connectionString);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        EnsureDatabaseFile(FileOf(connection));
        return dataSource;
    }

    /// <inheritdoc />
    public async Task<string> DropAsync(string connectionString, CancellationToken cancellationToken)
    {
        var dataSource = DataSourceOf(connectionString);

        // Cancellation is honoured only before anything is opened: opening a file: URI that may
        // create makes the missing file, and stopping between that and the delete would leave it
        // behind. What follows is local file work that finishes in moments.
        cancellationToken.ThrowIfCancellationRequested();
        var file = await FindFileAsync(connectionString, dataSource).ConfigureAwait(false);

        // Release this connection string's pooled handles so the files are not locked when they are
        // deleted; other databases' pools are left alone. The sidecars normally go away on a clean
        // close, but a crashed process (or a drop that failed part-way) leaves them behind, and stale
        // ones would poison a database later created at the same path.
        using (var pooled = new SqliteConnection(connectionString))
        {
            SqliteConnection.ClearPool(pooled);
        }

        foreach (var path in new[] { file, $"{file}-journal", $"{file}-wal", $"{file}-shm" })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        return dataSource;
    }

    /// <summary>
    /// Returns the path of the database's file, checked to be a SQLite database when it exists. When
    /// nothing exists at the path, it is still returned, so leftover sidecars beside it are cleared.
    /// </summary>
    private static async Task<string> FindFileAsync(string connectionString, string dataSource)
    {
        // A plain path is opened read-write without creating it. A file: URI is opened exactly as
        // given: its own parameters (mode=, and how SQLite decodes them) decide what it names, and
        // only SQLite reads them faithfully. An in-memory URI then opens no file and is refused
        // below; one that may create a missing file creates an empty one, which is deleted with
        // the rest.
        var builder = new SqliteConnectionStringBuilder(connectionString) { Pooling = false };
        if (!IsUri(dataSource))
        {
            builder.Mode = SqliteOpenMode.ReadWrite;
        }

        await using var connection = new SqliteConnection(builder.ConnectionString);
        try
        {
            // Opening reads nothing, so it succeeds for a damaged database; it fails when there is
            // no file to open, and when the file is there but cannot be opened.
            await connection.OpenAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == SqliteCantOpen)
        {
            var path = LocalPathOf(dataSource);
            if (path is null || File.Exists(path) || Directory.Exists(path))
            {
                throw;
            }

            return path;
        }

        var file = FileOf(connection);
        EnsureDatabaseFile(file);
        return file;
    }

    /// <summary>
    /// Whether SQLite reads a data source as a URI: only when it starts with a lower-case
    /// <c>file:</c>. Any other spelling is a plain path.
    /// </summary>
    private static bool IsUri(string dataSource) => dataSource.StartsWith("file:", StringComparison.Ordinal);

    /// <summary>The path SQLite resolved for the open connection's main database.</summary>
    private static string FileOf(SqliteConnection connection)
    {
        var file = connection.DataSource;
        if (string.IsNullOrEmpty(file))
        {
            throw new ArgumentException("The connection string names an in-memory database, which has no file.");
        }

        return file;
    }

    /// <summary>Refuses a file that is neither empty nor starts with the SQLite header.</summary>
    private static void EnsureDatabaseFile(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length == 0)
        {
            return;
        }

        var start = new byte[Header.Length];
        if (stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length
            || !start.AsSpan().SequenceEqual(Header))
        {
            throw new ArgumentException($"'{file}' is not a SQLite database, so it was left alone.");
        }
    }

    /// <summary>
    /// Resolves a data source to a local path the way the driver does, for a file it could not
    /// open. Returns <see langword="null"/> for a <c>file:</c> URI it cannot read as a local path.
    /// </summary>
    private static string? LocalPathOf(string dataSource)
    {
        if (IsUri(dataSource))
        {
            return LocalPathOfUri(dataSource);
        }

        var dataDirectory = AppDomain.CurrentDomain.GetData("DataDirectory") as string;
        if (string.IsNullOrEmpty(dataDirectory))
        {
            return Path.GetFullPath(dataSource);
        }

        if (dataSource.StartsWith(DataDirectoryMacro, StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(Path.Combine(dataDirectory, dataSource[DataDirectoryMacro.Length..]));
        }

        return Path.GetFullPath(Path.IsPathRooted(dataSource) ? dataSource : Path.Combine(dataDirectory, dataSource));
    }

    private static string? LocalPathOfUri(string uri)
    {
        var path = uri["file:".Length..];
        var end = path.IndexOfAny(['?', '#']);
        if (end >= 0)
        {
            path = path[..end];
        }

        if (path.StartsWith("//", StringComparison.Ordinal))
        {
            var slash = path.IndexOf('/', 2);
            var authority = slash < 0 ? path[2..] : path[2..slash];
            if (slash < 0 || (authority.Length > 0 && !authority.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            path = path[slash..];
        }

        path = Uri.UnescapeDataString(path);
        if (OperatingSystem.IsWindows() && path.Length >= 3 && path[0] == '/' && path[2] == ':')
        {
            path = path[1..];
        }

        return path.Length == 0 || path == ":memory:" ? null : Path.GetFullPath(path);
    }

    private static string DataSourceOf(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.DataSource))
        {
            throw new ArgumentException(
                "The connection string names no database (set Data Source).", nameof(connectionString));
        }

        if (builder.Mode == SqliteOpenMode.Memory)
        {
            throw new ArgumentException(
                "The connection string names an in-memory database, which has no file.", nameof(connectionString));
        }

        return builder.DataSource;
    }
}
