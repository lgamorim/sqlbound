using Microsoft.Data.Sqlite;

namespace SqlBound.Cli.IntegrationTests;

/// <summary>
/// End-to-end prepare against a real SQLite file, closing the loop this milestone's provider
/// dispatch exists for: a <c>sqlite://</c> connection URL routes to <see cref="SqlBound.Sqlite.SqliteQueryDescriber"/>
/// and the resulting snapshot carries the "sqlite" provider tag. Needs no Docker - SQLite is
/// embedded - so, unlike the SQL Server prepare tests, this needs no fixture-level skip.
/// </summary>
public sealed class PrepareRunnerSqliteTests : IDisposable
{
    private const string Source =
        """
        using System.Collections.Generic;
        using System.Data.Common;
        using System.Threading;
        using System.Threading.Tasks;
        using SqlBound;

        namespace App;

        public static partial class ItemQueries
        {
            [SqlQuery("SELECT id, name FROM items WHERE id = @id")]
            public static partial Task<Item> GetAsync(
                DbConnection connection, int id, CancellationToken cancellationToken = default);
        }

        public sealed record Item(int Id, string Name);
        """;

    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("sqlbound-prepare-sqlite-tests-");
    private readonly string _databasePath;

    public PrepareRunnerSqliteTests()
    {
        _databasePath = Path.Combine(_project.FullName, "app.db");
        using var connection = new SqliteConnection($"Data Source={_databasePath}");
        connection.Open();
        var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE items (id INTEGER NOT NULL PRIMARY KEY, name TEXT NOT NULL);";
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        // Microsoft.Data.Sqlite pools the native handle by default; clear it or the temp
        // directory delete below races the pooled file lock.
        SqliteConnection.ClearAllPools();
        _project.Delete(recursive: true);
    }

    private string SnapshotDirectory => Path.Combine(_project.FullName, ".sqlbound");

    [Fact]
    public async Task Should_WriteASqliteTaggedSnapshot_When_ConnectionUrlUsesTheSqliteScheme()
    {
        WriteSource(Source);

        var (exitCode, output) = await RunPrepareAsync();

        Assert.Equal(0, exitCode);
        Assert.Contains("1 added", output);
        var file = Assert.Single(Directory.GetFiles(SnapshotDirectory, "query-*.json"));
        var json = File.ReadAllText(file);
        Assert.Contains("\"provider\": \"sqlite\"", json);
        Assert.Contains("\"clrTypeText\": null", json);
    }

    [Fact]
    public async Task Should_KeepTheSnapshot_When_ALiteralIsRefactoredIntoAConst()
    {
        WriteSource(Source);
        await RunPrepareAsync();
        var snapshot = Assert.Single(Directory.GetFiles(SnapshotDirectory, "query-*.json"));
        WriteSource(Source.Replace(
            "[SqlQuery(\"SELECT id, name FROM items WHERE id = @id\")]",
            "private const string Sql = \"SELECT id, name FROM items WHERE id = @id\";\n\n    [SqlQuery(Sql)]"));

        var (exitCode, output) = await RunPrepareAsync();

        Assert.Equal(0, exitCode);
        Assert.Contains("1 unchanged, 0 removed", output);
        Assert.True(File.Exists(snapshot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_ExitOneAndLeaveDiskUntouched_When_DiscoveryCannotReadAQuery(bool check)
    {
        WriteSource(Source);
        await RunPrepareAsync();
        var before = SnapshotFiles();
        WriteSource(Source.Replace(
            "public sealed record Item",
            """
            public static partial class MoreQueries
            {
                private static readonly string Sql = "SELECT id FROM items";

                [SqlQuery(Sql)]
                public static partial Task<int> UnreadableAsync(DbConnection connection);
            }

            public sealed record Item
            """));

        var (exitCode, output) = await RunPrepareAsync(check);

        Assert.Equal(1, exitCode);
        Assert.Contains("error: ItemQueries.cs: the command text of 'UnreadableAsync'", output);
        Assert.Equal(before, SnapshotFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_RefuseAndLeaveDiskUntouched_When_TheFolderHoldsAnotherProvidersSnapshots(bool check)
    {
        // Two projects sharing one .sqlbound/ folder: each prepare would prune the other's snapshots.
        WriteSource(Source);
        await RunPrepareAsync();
        File.WriteAllText(
            Path.Combine(SnapshotDirectory, $"query-{new string('a', 64)}.json"),
            """{ "commandText": "SELECT 1", "provider": "sqlserver", "columns": [], "parameters": [] }""");
        var before = SnapshotFiles();

        var (exitCode, output) = await RunPrepareAsync(check);

        Assert.Equal(1, exitCode);
        Assert.Contains($"query-{new string('a', 64)}.json", output);
        Assert.Contains("'sqlserver'", output);
        Assert.Contains("'sqlite'", output);
        Assert.Equal(before, SnapshotFiles());
    }

    [Fact]
    public async Task Should_ReplaceTheSnapshot_When_ItsProviderCannotBeRead()
    {
        // An unreadable snapshot belongs to no provider: it is stale, not another project's.
        WriteSource(Source);
        Directory.CreateDirectory(SnapshotDirectory);
        var broken = Path.Combine(SnapshotDirectory, $"query-{new string('b', 64)}.json");
        File.WriteAllText(broken, "{ not json");

        var (exitCode, output) = await RunPrepareAsync();

        Assert.Equal(0, exitCode);
        Assert.Contains("1 removed", output);
        Assert.False(File.Exists(broken));
    }

    [Fact]
    public async Task Should_ExitOne_When_MSBuildCannotEvaluateTheProject()
    {
        WriteSource(Source);
        var projectFile = TestProject.Write(_project);
        File.WriteAllText(projectFile, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>");

        await using var output = new StringWriter();
        var exitCode = await PrepareRunner.RunAsync(
            projectFile, ConnectionUrl, check: false, configuration: null, output, TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
        Assert.StartsWith("error: 'dotnet msbuild' could not evaluate", output.ToString());
        Assert.False(Directory.Exists(SnapshotDirectory));
    }

    private string ConnectionUrl => $"sqlite://{_databasePath.Replace('\\', '/')}";

    private void WriteSource(string source) =>
        File.WriteAllText(Path.Combine(_project.FullName, "ItemQueries.cs"), source);

    private Dictionary<string, string> SnapshotFiles() =>
        Directory.GetFiles(SnapshotDirectory).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);

    private async Task<(int ExitCode, string Output)> RunPrepareAsync(bool check = false)
    {
        await using var output = new StringWriter();
        var exitCode = await PrepareRunner.RunAsync(
            TestProject.Write(_project), ConnectionUrl, check, configuration: null, output, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString());
    }
}
